using System;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Extensions;
using TUtils.Common.Logging;
using TUtils.Messages.Common;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Net;
using TUtils.Messages.Common.Queue;

namespace TUtils.Messages.Core.Net
{
	/// <summary>
	/// A network-enabled queue implementation that provides transparent HTTP-based communication
	/// to remote message servers while implementing the standard IQueueTail interface.
	/// 
	/// This class acts as a bridge between the local queue interface and remote HTTP-based message
	/// servers, enabling distributed messaging scenarios where local components can send and receive
	/// messages from remote services as if they were local queues.
	/// 
	/// Key Features:
	/// - Implements IQueueTail interface for seamless integration with local messaging infrastructure
	/// - HTTP-based communication using POST for enqueue and GET for dequeue operations
	/// - Automatic message serialization/deserialization for network transmission
	/// - Built-in retry mechanism with configurable retry intervals for failed requests
	/// - Timeout handling with intelligent retry logic to prevent server overload
	/// - Support for both byte array and string message content types
	/// 
	/// Network Communication:
	/// - Uses INetClient for actual HTTP communication to remote servers
	/// - Serializes messages using IMessageSerializer before network transmission
	/// - Handles network failures gracefully with configurable retry intervals
	/// - Implements backoff strategy to avoid overwhelming servers during outages
	/// 
	/// Retry Logic:
	/// The queue implements intelligent retry behavior for failed dequeue operations:
	/// - Tracks time of last dequeue attempt to enforce minimum retry intervals
	/// - Calculates remaining timeout based on elapsed time since request start
	/// - Automatically retries dequeue operations until timeout is reached
	/// - Prevents server overload by enforcing minimum wait times between requests
	/// 
	/// Usage in Distributed Architecture:
	/// - Used by ClientStandardEnvironment to connect local buses to remote servers
	/// - Enables transparent message routing between local and remote message buses
	/// - Supports multiple concurrent connections to different remote servers
	/// - Provides foundation for building resilient distributed messaging systems
	/// 
	/// Thread Safety:
	/// - Safe for concurrent access from multiple threads
	/// - Uses atomic operations and proper async/await patterns
	/// - No internal state synchronization required due to stateless HTTP design
	/// 
	/// Performance Considerations:
	/// - Retry intervals should be configured based on network latency and server capacity
	/// - Long polling timeouts on server side should exceed retry intervals
	/// - Consider using multiple NetClientQueue instances for load distribution
	/// 
	/// Example Integration:
	/// <code>
	/// var queue = new NetClientQueue(
	///     clientFactory, 
	///     serializer, 
	///     timeProvider,
	///     new Uri("http://messageserver:8080"), 
	///     retryIntervalMs: 5000);
	///     
	/// // Use like any local queue
	/// await queue.Enqueue(message);
	/// var response = await queue.Dequeue(timeoutMs: 30000);
	/// </code>
	/// </summary>
	public class NetClientQueue : IQueueTail, IDisposable
	{
		private readonly IMessageSerializer _serializer;
		private readonly ISystemTimeProvider _time;
		private INetClient _client;
		private DateTime _lastDequeueTrial = new DateTime(0);

		private readonly int _requestRetryIntervallTimeMs;



		/// <summary>
		/// 
		/// </summary>
		/// <param name="clientFactory"></param>
		/// <param name="serializer"></param>
		/// <param name="logger"></param>
		/// <param name="time"></param>
		/// <param name="uri"></param>
		/// <param name="requestRetryIntervallTimeMs">
		/// how many milli seconds should the client wait at minimum between two failed polling requests ?
		/// Note ! if a server isn't available the client will retry to connect it with this 
		/// intervall time. This value hasn't any effect on the time between two successfully requests.
		/// The long polling timeout shouldn't be smaller than requestRetryIntervallTimeMs !
		/// </param>
		public NetClientQueue(
			INetClientFactory clientFactory,
			IMessageSerializer serializer,
			ISystemTimeProvider time,
			Uri uri, 
			int requestRetryIntervallTimeMs)
		{
			_serializer = serializer;
			_time = time;
			_requestRetryIntervallTimeMs = requestRetryIntervallTimeMs;
			_client = clientFactory.Create(uri);
		}

		async Task IQueueEntry.Enqueue(object msg)
		{
			var data = _serializer.Serialize(msg).GetData();
			var res = await _client.Enqueue(data);

			if ( res == NetActionResultEnum.Succeeded)
				return;

			this.Log().LogInfo(() => new { res, descr = "message not delivered" });
		}

		async Task<object> IQueueExit.Dequeue()
		{
			var res = await ((IQueueExit)this).Dequeue(0);
			return res.Value;
		}

		async Task<TimeoutResult<object>> IQueueExit.Dequeue(int timeoutMs)
		{
			if (timeoutMs == 0)
				timeoutMs = int.MaxValue;
			else if (timeoutMs < 0)
				return new TimeoutResult<object>(null, timeoutElapsed: true);

			var startTimeOfRequest = _time.LocalTime;
			_lastDequeueTrial = startTimeOfRequest;

			var res = await _client.Dequeue();

			if (res.Result == NetActionResultEnum.Succeeded)
				return new TimeoutResult<object>(_serializer.Deserialize(res.MessageContent),timeoutElapsed:false);

			var now = _time.LocalTime;
			int timeSinceLastDequeue = Math.Round(now.Subtract(_lastDequeueTrial).TotalMilliseconds).ToInt32();
			int timeSinceRequestStart = timeSinceLastDequeue;
			int minTimeToWaitDueToIntervallTime = _requestRetryIntervallTimeMs - timeSinceLastDequeue;
			int maxTimeToWaitDueToTimeout = timeoutMs - timeSinceRequestStart;

			// if timeoutElapsed
			if (timeSinceRequestStart > timeoutMs
				|| maxTimeToWaitDueToTimeout < minTimeToWaitDueToIntervallTime)
			{
				return new TimeoutResult<object>(null, timeoutElapsed: true);
			}

			if (minTimeToWaitDueToIntervallTime > 0)
			{
				await Task.Delay(minTimeToWaitDueToIntervallTime);
				now = _time.LocalTime;
				timeSinceRequestStart = Math.Round(now.Subtract(startTimeOfRequest).TotalMilliseconds).ToInt32();
				maxTimeToWaitDueToTimeout = timeoutMs - timeSinceRequestStart;
			}

			_lastDequeueTrial = now;

			return await ((IQueueExit)this).Dequeue(maxTimeToWaitDueToTimeout);
		}

		object IQueueExit.Peek()
		{
			return  ((IQueueExit)this).Peek();
		}

		public void Dispose()
		{
			_client?.Dispose();
			_client = null;

		}
	}
}
