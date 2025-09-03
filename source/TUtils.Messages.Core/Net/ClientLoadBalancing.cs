using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Async;
using TUtils.Common.Common;
using TUtils.Common.Logging;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Net;

// ReSharper disable NonReadonlyMemberInGetHashCode

namespace TUtils.Messages.Core.Net
{
	/// <summary>
	/// Advanced load balancing and DDoS protection system for message servers that manages
	/// client request rates and prevents server overload through intelligent prioritization
	/// and throttling mechanisms.
	/// 
	/// This sophisticated implementation provides multi-layered protection against server overload
	/// by tracking client request patterns, implementing fair resource allocation, and gracefully
	/// handling peak load situations through request queuing and selective dropping.
	/// 
	/// Core Functionality:
	/// - Tracks request rates per client IP address over time
	/// - Implements fair queuing with priority based on historical request patterns
	/// - Provides protection against sophisticated DDoS attacks that mimic normal user behavior
	/// - Uses two-stage queuing system for optimal performance under load
	/// - Automatically drops excessive requests from high-frequency clients
	/// 
	/// Anti-DDoS Protection:
	/// The system protects against subtle DDoS attacks that traditional firewalls cannot detect:
	/// - Monitors requests per minute per IP address
	/// - Prioritizes clients with lower historical request rates
	/// - Identifies and throttles clients making excessive requests
	/// - Maintains server responsiveness for legitimate users during attacks
	/// 
	/// Two-Level Queuing Architecture:
	/// The implementation uses a sophisticated two-stage queuing system for optimal performance:
	/// 
	/// Level 1 (Fast Lane - Normal Priority Thread):
	/// - MayReceiveRequest() quickly adds requests to step-1 queue
	/// - TaskPump1 moves requests from step-1 to step-2 queue
	/// - Minimal blocking ensures responsive API for incoming requests
	/// 
	/// Level 2 (Processing Lane - Low Priority Thread):  
	/// - TaskPump2 processes requests from step-2 queue
	/// - Low priority ensures server resources remain available for actual work
	/// - Implements queue shrinking when system is overloaded
	/// 
	/// Request Prioritization Algorithm:
	/// Requests are ordered by client request rate, with lower rates getting higher priority:
	/// - New clients (no history): Highest priority (rate = 0)
	/// - Occasional clients: High priority (low rate)
	/// - Frequent clients: Lower priority (higher rate)
	/// - Abusive clients: Lowest priority, requests may be dropped
	/// 
	/// Performance Characteristics:
	/// - Non-blocking MayReceiveRequest() returns immediately with Task&lt;bool&gt;
	/// - Background threads handle all heavy processing
	/// - Queue size limits prevent memory exhaustion
	/// - Priority-based processing ensures fairness
	/// 
	/// Thread Safety Design:
	/// The implementation uses careful lock ordering to prevent deadlocks:
	/// - _sync1: Protects level-1 queue (short-held locks)
	/// - _sync2: Protects level-2 queue (potentially long-held locks)
	/// - Lock ordering: Always acquire _sync2 before _sync1 to prevent deadlock
	/// - Never hold _sync1 while waiting for _sync2
	/// 
	/// Usage in Server Architecture:
	/// - Integrated into ServerStandardEnvironment for incoming request management
	/// - Used by NetServer to throttle client connections
	/// - Provides foundation for scalable multi-client message servers
	/// 
	/// Configuration Guidelines:
	/// - maxCountOfWaitingTasks: Balance between fairness and memory usage
	/// - Consider server CPU capacity when setting queue limits
	/// - Monitor request rates to tune throttling parameters
	/// 
	/// Example Integration:
	/// <code>
	/// var loadBalancer = new ClientLoadBalancing(
	///     cancellationToken,
	///     uniqueTimeStampCreator,
	///     systemTimeProvider,
	///     maxCountOfWaitingTasks: 100);
	/// 
	/// // In server request handler
	/// bool mayProceed = await loadBalancer.MayReceiveRequest(clientIpAddress);
	/// if (mayProceed)
	/// {
	///     // Process client request
	///     ProcessClientRequest();
	/// }
	/// else
	/// {
	///     // Request throttled due to overload
	///     return ThrottledResponse();
	/// }
	/// </code>
	/// </summary>
	/// <remarks>
	/// The two-level queuing system is essential for maintaining server responsiveness:
	/// 
	/// Without this design, low-priority TaskPump2 could block high-priority request processing
	/// when it holds locks for extended periods. The dual-queue approach ensures that:
	/// - MayReceiveRequest() always returns quickly (level-1 only)
	/// - Heavy processing happens in background (level-2)
	/// - Server remains responsive even under extreme load
	/// 
	/// Lock Ordering Rules:
	/// - NEVER acquire _sync1 while holding _sync2 (deadlock risk)
	/// - ALWAYS acquire _sync2 before _sync1 when both are needed
	/// - Keep _sync1 locks as short as possible
	/// - _sync2 may be held longer due to low thread priority
	/// </remarks>
	public class ClientLoadBalancing : IClientLoadBalancing, IDisposable
	{
		#region types

		private class WaitingTask : IComparable<WaitingTask>, IEquatable<WaitingTask>
		{
			private readonly double _requestsPerMinuteRate;
			private readonly long _id;
			public TaskCompletionSource<bool> Tcs { get; }

			public WaitingTask(
				double requestsPerMinuteRate,
				long id,
				TaskCompletionSource<bool> tcs)
			{
				_requestsPerMinuteRate = requestsPerMinuteRate;
				_id = id;
				Tcs = tcs;
			}

			public int CompareTo(WaitingTask other)
			{
				if (_requestsPerMinuteRate < other._requestsPerMinuteRate)
					return -1;
				if (_requestsPerMinuteRate > other._requestsPerMinuteRate)
					return 1;
				if (_id < other._id)
					return -1;
				if (_id > other._id)
					return 1;
				return 0;
			}

			public override bool Equals(object obj)
			{
				return Equals(obj as WaitingTask);
			}

			public override int GetHashCode()
			{
				unchecked
				{
					return (_requestsPerMinuteRate.GetHashCode()*397) ^ _id.GetHashCode();
				}
			}

			public bool Equals(WaitingTask other)
			{
				if (ReferenceEquals(null, other)) return false;
				if (ReferenceEquals(this, other)) return true;

				return
					// ReSharper disable once CompareOfFloatsByEqualityOperator
					_requestsPerMinuteRate == other._requestsPerMinuteRate
					&& _id == other._id;
			}


			public static bool operator ==(WaitingTask o1, WaitingTask o2)
			{
				if (ReferenceEquals(o1, null))
					return ReferenceEquals(o2, null);
				if (ReferenceEquals(o2, null))
					return false;
				return o1.Equals(o2);
			}

			public static bool operator !=(WaitingTask o1, WaitingTask o2)
			{
				return !(o1 == o2);
			}
		}

		private class ClientInfo
		{
			private readonly ISystemTimeProvider _timeProvider;
			private DateTime _startTimeMessurement;
			private double _countOfRequests;

			public ClientInfo(
				DateTime startTimeMessurement,
				ISystemTimeProvider timeProvider)
			{
				_timeProvider = timeProvider;
				_startTimeMessurement = startTimeMessurement;
				_countOfRequests = 1;
			}

			private double GetCountOfRequestsPerMinute(DateTime now)
			{
				var minutes = (now - _startTimeMessurement).TotalMinutes;
				return _countOfRequests / minutes;
			}

			private void Normalize(DateTime now)
			{
				var minutes = (now - _startTimeMessurement).TotalMinutes;
				_startTimeMessurement = now - new TimeSpan(0, minutes: 1, seconds: 0);
				_countOfRequests /= minutes;
			}

			/// <summary>
			/// Informs this management unit, that the referred client is requesting the server now.
			/// Returns the request per minute rate, before this request has been made and updates the rate afterwards.
			/// </summary>
			/// <returns></returns>
			public double TouchNow()
			{
				var now = _timeProvider.LocalTime;
				Normalize(now);
				_countOfRequests += 1;
				return GetCountOfRequestsPerMinute(now);
			}
		}

		#endregion

		#region fields

		private readonly object _sync1 = new object();
		private readonly object _sync2 = new object();
		private readonly Dictionary<IPAddress, ClientInfo> _clientInfos = new Dictionary<IPAddress, ClientInfo>();

		private readonly SortedDictionary<WaitingTask, bool> _waitingTasksStep1 = new SortedDictionary<WaitingTask, bool>();
		private readonly SortedDictionary<WaitingTask, bool> _waitingTasksStep2 = new SortedDictionary<WaitingTask, bool>();

		private readonly IUniqueTimeStampCreator _uniqueTimeStampCreator;
		private readonly ISystemTimeProvider _timeProvider;
		private readonly int _maxCountOfWaitingTasks;
		private CancellationTokenRegistration _cancelRegistration;
		private readonly AsyncEvent _taskInsertedInPump1;
		private readonly AsyncEvent _taskInsertedInPump2;

		#endregion

		#region constructor

		/// <summary>
		/// 
		/// </summary>
		/// <param name="cancellationToken"></param>
		/// <param name="logger"></param>
		/// <param name="uniqueTimeStampCreator"></param>
		/// <param name="timeProvider"></param>
		/// <param name="maxCountOfWaitingTasks">
		/// how many messages may be queued due to system performance overload, till some messages may be removed automatically ?
		/// </param>
		public ClientLoadBalancing(
			CancellationToken cancellationToken, 
			IUniqueTimeStampCreator uniqueTimeStampCreator,
			ISystemTimeProvider timeProvider,
			int maxCountOfWaitingTasks)
		{
			_uniqueTimeStampCreator = uniqueTimeStampCreator;
			_timeProvider = timeProvider;
			_maxCountOfWaitingTasks = maxCountOfWaitingTasks;
			_cancelRegistration = cancellationToken.Register(OnCanceled);
			_taskInsertedInPump1 = new AsyncEvent(cancellationToken);
			_taskInsertedInPump2 = new AsyncEvent(cancellationToken);
			AsyncThreadStarter.Start(
				threadName: "DDOSAttackShield_Step1",
				cancellationToken: cancellationToken,
				threadPriority: ThreadPriority.Normal,
				synchronousThreadMethod: TaskPump1);
			AsyncThreadStarter.Start(
				threadName: "DDOSAttackShield_Step2",
				cancellationToken: cancellationToken,
				threadPriority: ThreadPriority.Lowest,
				synchronousThreadMethod: TaskPump2);
		}

		#endregion

		#region private / Members

		/// <summary>
		/// TaskPump1 is a thread which pumps tasks from queue _waitingTasksStep1 to queue _waitingTasksStep2.
		/// TaskPump2 is a thread which handles tasks from queue _waitingTasksStep2.
		/// TaskPump2 is lower priorized. TaskPump1 is normal priorized.
		/// TaskPump2 locks _sync2 to read the tasks. When locking it, TaskPump2 prevents all other threads
		/// from runnnig, when they are waiting for _sync2, which is locked by the lower priorized thread TaskPump2.
		/// The only thread, which waits for _sync2 is TaskPump1, which may be blocked for a while.
		/// The system thread calls MayReceiveRequest() which fills queue _waitingTasksStep1 and locks _sync1.
		/// So the queue _waitingTasksStep1 will be filled independent of TaskPump2. Requests from IPs,
		/// which haven't made a request for a long time, will pass all other requests from other IPs.
		/// Since TaskPump2 is lower priorized, the server won't get many requests, when it's heavy busy.
		/// Moreover only requests from IPs which haven't made requests successfully for a long time will be prefered.
		/// </summary>
		/// <param name="cancellationToken"></param>
		/// <returns></returns>
		private bool TaskPump1(CancellationToken cancellationToken)
		{
			// Note ! In a "_sync2" locked section we may lock _sync1,
			// but we may not lock _sync2, when we are in a "_sync1" locked section.
			// Otherwise we got a circular call situation ==> dead lock risk.
			// Note ! In a "_sync1" locked section we may not wait a long time.
			// This could be, if we would wait endless for _sync2-object inside a _sync1-section.
			// So we lock first _sync2 and then _sync1.
			while (true)
			{
				Task waitingForTaskInserted = null;
				cancellationToken.ThrowIfCancellationRequested();

				lock (_sync2)
				{
					lock (_sync1)
					{
						var count = _waitingTasksStep1.Count;
						if (count == 0)
						{
							waitingForTaskInserted = _taskInsertedInPump1.RegisterForEvent();
						}
						else
						{
							foreach (var waitingTask in _waitingTasksStep1)
								_waitingTasksStep2.Add(waitingTask.Key,true);

							_waitingTasksStep1.Clear();
							this.Log().LogInfo(() => new { messageCnt = count, descr = "task pump 1" });
						}
					}
				}
				if ( waitingForTaskInserted == null )
					_taskInsertedInPump2.Rise();
				waitingForTaskInserted?.Wait(cancellationToken);
			}
			// ReSharper disable once FunctionNeverReturns
		}

		private bool TaskPump2(CancellationToken cancellationToken)
		{
			while (true)
			{
				Task waitingForTaskInserted = null;
				cancellationToken.ThrowIfCancellationRequested();
				lock (_sync2)
				{
					if (_waitingTasksStep2.Count == 0)
					{
						waitingForTaskInserted = _taskInsertedInPump2.RegisterForEvent();
					}
					else
					{
						var waitingTask = _waitingTasksStep2.First().Key;
						waitingTask.Tcs.TrySetResult(true);
						_waitingTasksStep2.Remove(waitingTask);
						ShrinkQueue(_waitingTasksStep2);
						// don't log because this blocks logger by a lower priorized thread !
						// _logger.LogInfo(this, "one message pumped (task pump 1)");
					}
				}

				waitingForTaskInserted?.Wait(cancellationToken);
			}
			// ReSharper disable once FunctionNeverReturns
		}

		private void OnCanceled()
		{
			lock (_sync1)
			{
				foreach (var waitingTask in _waitingTasksStep1)
					waitingTask.Key.Tcs.TrySetCanceled();

				_waitingTasksStep1.Clear();
			}

			lock (_sync2)
			{
				foreach (var waitingTask in _waitingTasksStep2)
					waitingTask.Key.Tcs.TrySetCanceled();

				_waitingTasksStep2.Clear();
			}
		}

		private void ShrinkQueue(SortedDictionary<WaitingTask, bool> queue)
		{
			var currentCountOfTasks = queue.Count;
			if (currentCountOfTasks > _maxCountOfWaitingTasks)
			{
				for (int i = 0; i < currentCountOfTasks - _maxCountOfWaitingTasks; i++)
				{
					var waitingTask = queue.Last().Key;
					queue.Remove(waitingTask);
					waitingTask.Tcs.TrySetResult(false);
				}
			}
		}

		#endregion

		#region IClientLoadBalancing

		Task<bool> IClientLoadBalancing.MayReceiveRequest(IPAddress sender)
		{
			var tcs = new TaskCompletionSource<bool>();
			var id = _uniqueTimeStampCreator.Create();

			lock (_sync1)
			{
				ClientInfo clientInfo;
				double oldRequestPerMinuteRate;

				if (!_clientInfos.TryGetValue(sender, out clientInfo))
				{
					clientInfo = new ClientInfo(_timeProvider.LocalTime, _timeProvider);
					_clientInfos[sender] = clientInfo;
					oldRequestPerMinuteRate = 0;
				}
				else
				{
					oldRequestPerMinuteRate = clientInfo.TouchNow();
				}

				_waitingTasksStep1.Add(new WaitingTask(oldRequestPerMinuteRate,id,tcs),true);
				ShrinkQueue(_waitingTasksStep1);
			}

			_taskInsertedInPump1.Rise();
			return tcs.Task;
		}

		#endregion

		#region IDisposable

		public void Dispose()
		{
			_cancelRegistration.Dispose();
			OnCanceled();
		}

		#endregion
	}
}
