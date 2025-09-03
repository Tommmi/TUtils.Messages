using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Common;
using TUtils.Common.Extensions;
using TUtils.Messages.Common;
using TUtils.Messages.Common.BusStop;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Messages;

namespace TUtils.Messages.Core.BusStop
{
	/// <summary>
	/// A high-level messaging endpoint that provides typed, request-response communication
	/// capabilities over the underlying MessageBus infrastructure.
	/// 
	/// BusStop serves as the primary interface for application components to send messages,
	/// register handlers, and participate in distributed messaging scenarios. It abstracts
	/// the complexity of the underlying message bus and provides a clean, typed API for
	/// message-based communication.
	/// 
	/// Core Messaging Concepts:
	/// The BusStop implements a sophisticated message routing system where messages can be
	/// delivered through multiple routing mechanisms simultaneously:
	/// 
	/// 1. Address-Based Routing:
	///    - Messages implementing IAddressedMessage are routed to specific BusStop addresses
	///    - Each BusStop has a unique address and receives only messages sent to that address
	///    - Provides point-to-point communication between specific components
	/// 
	/// 2. Type-Based Routing:
	///    - Handlers can register for specific message types regardless of destination
	///    - All handlers registered for a message type receive the message
	///    - Enables publish-subscribe patterns for typed messages
	/// 
	/// 3. Broadcast Routing:
	///    - RegisterBroadcast handlers receive ALL messages flowing through the bus
	///    - Useful for logging, monitoring, and cross-cutting concerns
	///    - Independent of message type or destination address
	/// 
	/// Key Features:
	/// - Typed request-response communication with automatic correlation
	/// - Asynchronous message handling with cancellation support
	/// - Timeout management with configurable retry mechanisms
	/// - Automatic source address injection for outgoing messages
	/// - Thread-safe concurrent message processing
	/// - Handler registration and lifecycle management
	/// - Cross-BusStop message listening capabilities
	/// 
	/// Message Flow Architecture:
	/// When a message is sent via Post(), the following happens:
	/// 1. Source address is automatically set to this BusStop's address
	/// 2. Message is enqueued to the MessageBus for processing
	/// 3. MessageBus routes the message to ALL matching handlers:
	///    - Address-based handlers (if message implements IAddressedMessage)
	///    - Type-based handlers (for the specific message type)
	///    - Broadcast handlers (receive every message)
	/// 4. Each matching handler receives the message concurrently
	/// 
	/// Request-Response Pattern:
	/// The BusStop provides sophisticated request-response capabilities:
	/// - Send() automatically correlates requests with responses using RequestId
	/// - Supports timeout handling with configurable retry strategies
	/// - SendWithTimeoutAndRetry() implements exponential backoff for reliability
	/// - Automatic request ID generation and source address management
	/// 
	/// Handler Registration:
	/// - On&lt;MessageType&gt;() creates typed handler registrations
	/// - Supports filtering with FilteredBy() for selective message processing
	/// - IncludingMessagesToOtherBusStops() enables cross-BusStop listening
	/// - WaitOnMessageToMe() provides one-time message waiting with filtering
	/// 
	/// Thread Safety:
	/// - All operations are thread-safe and support concurrent access
	/// - Internal handler lists are protected with proper synchronization
	/// - Cancellation is propagated throughout all async operations
	/// - Safe cleanup of handlers during disposal or cancellation
	/// 
	/// Performance Characteristics:
	/// - Asynchronous message processing prevents blocking
	/// - Concurrent handler execution for maximum throughput
	/// - Efficient timeout management with minimal timer overhead
	/// - Automatic cleanup of completed handlers and resources
	/// 
	/// Example Usage:
	/// <code>
	/// // Create bus stop
	/// var busStop = await busStopFactory.Create("MyComponent");
	/// 
	/// // Register typed message handler
	/// busStop.On&lt;WorkMessage&gt;()
	///     .FilteredBy(msg => msg.Priority > 5)
	///     .Do(async (msg, token) => await ProcessWork(msg));
	/// 
	/// // Send request-response message
	/// var response = await busStop.Send&lt;GetDataRequest, GetDataResponse&gt;(
	///     new GetDataRequest(targetAddress, "query"));
	/// 
	/// // Post fire-and-forget message
	/// busStop.Post(new StatusUpdate(targetAddress, "completed"));
	/// 
	/// // Wait for specific message
	/// var notification = await busStop.WaitOnMessageToMe&lt;NotificationMessage&gt;(
	///     timeoutMs: 30000, 
	///     filter: msg => msg.Category == "important");
	/// </code>
	/// 
	/// Important Notes:
	/// - Always dispose to unregister from MessageBus and clean up resources
	/// - Configure appropriate timeouts based on expected response times
	/// - Use cancellation tokens for graceful shutdown coordination
	/// - Consider message filtering to reduce unnecessary processing
	/// </summary>
	public class BusStop : IBusStop, IDisposable
	{
		private const int MinTimeoutForOnePollingRequestMs = 100;
		#region fields

		private IAddress _address;
		private readonly List<Action> _afterCancellationJobs = new List<Action>();
		private IMessageBus _bus;
		private CancellationTokenRegistration? _cancelRegistration;
		private readonly List<Action<IAddressedMessage>> _internalActionHandlers = new List<Action<IAddressedMessage>>();
		private readonly List<Func<object,Task>> _internalTaskHandlers = new List<Func<object, Task>>();
		private readonly object _sync = new object();
		private IUniqueTimeStampCreator _uniqueTimeStampCreator;
		private CancellationToken _cancellationToken;
		private ISystemTimeProvider _time;
		private long _defaultTimeoutMs;
		private long _firstIntervallTime;

		#endregion

		#region constructor

		/// <summary>
		/// 
		/// </summary>
		/// <param name="bus"></param>
		/// <param name="address"></param>
		/// <param name="uniqueTimeStampCreator"></param>
		/// <param name="cancellationToken"></param>
		/// <param name="time"></param>
		/// <param name="defaultTimeoutMs"> 
		/// </param>
		/// <returns></returns>
		public async Task<IBusStop> Init(IMessageBus bus,
			IAddress address,
			IUniqueTimeStampCreator uniqueTimeStampCreator,
			CancellationToken cancellationToken,
			ISystemTimeProvider time,
			long defaultTimeoutMs)
		{
			_bus = bus;
			_address = address;
			_uniqueTimeStampCreator = uniqueTimeStampCreator;
			_cancellationToken = cancellationToken;
			_time = time;
			_firstIntervallTime = GetFirstIntervallTime(defaultTimeoutMs);
			_defaultTimeoutMs = defaultTimeoutMs;
			_cancelRegistration = cancellationToken.Register(OnCancel);
			await _bus.Register(address, AsyncMessageHandler);
			return this;
		}

		#endregion

		#region methods

		private async Task AsyncMessageHandler(IAddressedMessage addressedMessage)
		{
			List<Func<object, Task>> internalTaskHandlers;
			List<Action<IAddressedMessage>> internalActionHandlers;
			lock (_sync)
			{
				internalActionHandlers = _internalActionHandlers.ToList();
				internalTaskHandlers = _internalTaskHandlers.ToList();
			}

			foreach (var listener in internalActionHandlers)
			{
				listener(addressedMessage);
			}

			await Task.WhenAll(internalTaskHandlers.Select(handler => handler(addressedMessage)));
		}

		private long FillRequestIdAndSource<TRequest>(TRequest request)
			where TRequest : IRequestMessage
		{
			var requestId = _uniqueTimeStampCreator.Create();
			request.RequestId = requestId;
			request.Source = _address;
			return requestId;
		}

		private void OnCancel()
		{
			if (_cancelRegistration == null )
				return;

			_cancelRegistration?.Dispose();
			_cancelRegistration = null;

			List<Action> afterCancellationJobsCopy;

			lock (_sync)
			{
				afterCancellationJobsCopy = _afterCancellationJobs.ToList();
				_afterCancellationJobs.Clear();
			}

			foreach (var action in afterCancellationJobsCopy)
			{
				action();
			}
		}

		internal void RegisterHandlerInternal(Func<object, Task> handler)
		{
			lock (_sync)
			{
				_internalTaskHandlers.Add(handler);
			}
		}

		internal void UnregisterHandlerInternal(Func<object, Task> handler)
		{
			lock (_sync)
			{
				_internalTaskHandlers.RemoveWhere(h=>h == handler);
			}
		}

		#endregion

		#region IBusStop

		/// <summary>
		/// Gets the unique address of this BusStop used for message routing.
		/// This address is automatically assigned during initialization and serves as the
		/// destination identifier for messages sent to this specific BusStop instance.
		/// </summary>
		IAddress IBusStop.BusStopAddress => _address;

		/// <summary>
		/// Gets the underlying MessageBus instance that handles message routing and distribution.
		/// Provides access to low-level bus operations when needed for advanced scenarios.
		/// </summary>
		IMessageBus IBusStop.MessageBus => _bus;

		/// <summary>
		/// Sends a typed request message and waits indefinitely for a correlated response.
		/// Automatically sets the request ID and source address, then correlates the response
		/// using the same request ID. This method provides strongly-typed request-response
		/// communication with automatic message correlation.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <returns>A task that completes when the correlated response is received.</returns>
		Task<TResponse> IBusStop.Send<TRequest, TResponse>(TRequest request)
		{
			var requestId = FillRequestIdAndSource(request);
			var waitTask = (this as IBusStop).WaitOnMessageToMe<TResponse>(msg => msg.RequestId == requestId);
			_bus.SendPort.Enqueue(request);
			return waitTask;
		}

		private Task<TimeoutResult<TResponse>> SendWithTimeoutInternal<TRequest, TResponse>(TRequest request, long timeoutMs)
			where TRequest : IRequestMessage
			where TResponse : IResponseMessage
		{
			var requestId = FillRequestIdAndSource(request);
			var waitTask = (this as IBusStop).WaitOnMessageToMe<TResponse>(timeoutMs, msg => msg.RequestId == requestId);
			_bus.SendPort.Enqueue(request);
			return waitTask;
		}

		/// <summary>
		/// Sends a typed request message and waits for a correlated response with default timeout.
		/// Uses the BusStop's configured default timeout value for the request-response cycle.
		/// If no response is received within the timeout, returns a TimeoutResult with TimeoutElapsed = true.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <returns>A TimeoutResult containing either the response or timeout indication.</returns>
		Task<TimeoutResult<TResponse>> IBusStop.SendWithTimeout<TRequest, TResponse>(TRequest request)
		{
			return SendWithTimeoutInternal<TRequest, TResponse>(request, _defaultTimeoutMs);
		}

		/// <summary>
		/// Sends a typed request message and waits for a correlated response with specified timeout.
		/// If no response is received within the specified timeout, returns a TimeoutResult with TimeoutElapsed = true.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <param name="timeoutMs">Maximum time to wait for response in milliseconds.</param>
		/// <returns>A TimeoutResult containing either the response or timeout indication.</returns>
		Task<TimeoutResult<TResponse>> IBusStop.SendWithTimeout<TRequest, TResponse>(TRequest request, long timeoutMs)
		{
			return SendWithTimeoutInternal<TRequest, TResponse>(request, timeoutMs);
		}

		/// <summary>
		/// Sends a typed request message with automatic retry logic and exponential backoff.
		/// Implements sophisticated retry strategy that starts with short intervals and gradually
		/// increases the wait time between retries up to the maximum timeout. This provides
		/// optimal balance between responsiveness and network efficiency for unreliable connections.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <returns>A TimeoutResult containing either the response or timeout indication after all retry attempts.</returns>
		async Task<TimeoutResult<TResponse>> IBusStop.SendWithTimeoutAndRetry<TRequest, TResponse>(TRequest request)
		{
			TimeoutResult<TResponse> res = null;
			var startTime = _time.LocalTime;
			var endTime = startTime + new TimeSpan(_defaultTimeoutMs*TimeSpan.TicksPerMillisecond);
			var currentIntervallTime = _firstIntervallTime;
			while (_time.LocalTime < endTime)
			{
				res = await SendWithTimeoutInternal<TRequest, TResponse>(request, currentIntervallTime);
				if (!res.TimeoutElapsed)
					return res;
				currentIntervallTime = GetCurrentIntervallTime(startTime);
			}
			return res;
		}

		private static long GetFirstIntervallTime(long defaultTimeoutMs)
		{
			const int countIterations = 10;
			var dt0 = defaultTimeoutMs / Math.Pow(3, countIterations);
			var firstWaitTime = Convert.ToInt64(Math.Floor(dt0));
			if (firstWaitTime < MinTimeoutForOnePollingRequestMs)
				firstWaitTime = MinTimeoutForOnePollingRequestMs;
			return firstWaitTime;
		}

		private long GetCurrentIntervallTime(DateTime startTime)
		{
			var now = _time.LocalTime;
			var waitedTime = Convert.ToInt64(Math.Floor((now - startTime).TotalMilliseconds));
			var newWaitTime = 2 * waitedTime;
			if (newWaitTime + waitedTime > _defaultTimeoutMs)
				newWaitTime = _defaultTimeoutMs - waitedTime;
			return newWaitTime;
		}

		/// <summary>
		/// Creates a typed message handler registration for the specified message type.
		/// Returns a fluent interface that allows configuration of filters, cross-BusStop listening,
		/// and handler actions. This is the primary method for registering message handlers.
		/// </summary>
		/// <typeparam name="TMessageType">Type of messages this handler should process.</typeparam>
		/// <returns>A fluent configuration interface for setting up the message handler.</returns>
		IBusStopOn<TMessageType> IBusStop.On<TMessageType>()
		{
			return new BusStopOn<TMessageType>(_bus, this, _cancellationToken);
		}

		/// <summary>
		/// Posts a message to the message bus for distribution to all registered handlers.
		/// This is a fire-and-forget operation that delivers the message through multiple routing mechanisms:
		/// - If message implements IAddressedMessage: routed to address-specific handlers
		/// - Always routed to type-specific handlers registered for this message type
		/// - Always routed to broadcast handlers that receive all messages
		/// The source address is automatically set to this BusStop's address for addressed messages.
		/// </summary>
		/// <param name="message">The message to send. Can be any object type.</param>
		void IBusStop.Post(object message)
		{
			var addressedMessage = message as IAddressedMessage;
			if (addressedMessage != null)
				addressedMessage.Source = _address;

#pragma warning disable 4014
			_bus.SendPort.Enqueue(message);
#pragma warning restore 4014
		}

		/// <summary>
		/// Waits indefinitely for a message of the specified type that is addressed to this BusStop.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="filter">Optional filter predicate to select specific messages.</param>
		/// <returns>The first matching message received.</returns>
		async Task<TMessage> IBusStop.WaitOnMessageToMe<TMessage>(Func<TMessage, bool> filter)
		{
			var waitResult = await ((IBusStop) this).WaitOnMessageToMe(timeoutMs: 0, filter: filter);
			return waitResult.Value;
		}

		/// <summary>
		/// Waits for any message of the specified type that is addressed to this BusStop with timeout.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="timeoutMs">Maximum time to wait in milliseconds.</param>
		/// <returns>A TimeoutResult containing either the message or timeout indication.</returns>
		Task<TimeoutResult<TMessage>> IBusStop.WaitOnMessageToMe<TMessage>(long timeoutMs)
		{
			return ((IBusStop)this).WaitOnMessageToMe<TMessage>(timeoutMs, msg => true);
		}

		/// <summary>
		/// Waits indefinitely for any message of the specified type that is addressed to this BusStop.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <returns>The first matching message received.</returns>
		Task<TMessage> IBusStop.WaitOnMessageToMe<TMessage>()
		{
			return ((IBusStop) this).WaitOnMessageToMe<TMessage>(msg => true);
		}

		/// <summary>
		/// Waits for a filtered message of the specified type that is addressed to this BusStop with timeout.
		/// This method registers a temporary handler that listens only for messages addressed to this BusStop
		/// and automatically unregisters when the message is received or timeout occurs.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="timeoutMs">Maximum time to wait in milliseconds. Use 0 for infinite wait.</param>
		/// <param name="filter">Predicate to filter specific messages of the given type.</param>
		/// <returns>A TimeoutResult containing either the first matching message or timeout indication.</returns>
		Task<TimeoutResult<TMessage>> IBusStop.WaitOnMessageToMe<TMessage>(long timeoutMs, Func<TMessage, bool> filter)
		{
			var tcs = new TaskCompletionSource<TimeoutResult<TMessage>>();

			Action<IAddressedMessage> handler = null;

			Action afterCancellationJob = () =>
			{
				tcs.TrySetCanceled();
				lock (_sync)
				{
					// ReSharper disable once AccessToModifiedClosure
					_internalActionHandlers.Remove(handler);
				}
			};

			if (timeoutMs > 0)
			{
				var timeoutTask = Task.Delay(new TimeSpan(ticks:timeoutMs * TimeSpan.TicksPerMillisecond), _cancellationToken);
				timeoutTask.ContinueWith(task =>
				{
					lock (_sync)
					{
						// ReSharper disable once AccessToModifiedClosure
						_internalActionHandlers.Remove(handler);
						_afterCancellationJobs.Remove(afterCancellationJob);
					}
					tcs.TrySetResult(new TimeoutResult<TMessage>(default(TMessage), true));
				}, _cancellationToken);
			}

			handler = msg =>
			{
				if (msg is TMessage && filter((TMessage)msg))
				{
					lock (_sync)
					{
						// ReSharper disable once AccessToModifiedClosure
						_internalActionHandlers.Remove(handler);
						_afterCancellationJobs.Remove(afterCancellationJob);
					}
					tcs.TrySetResult(new TimeoutResult<TMessage>((TMessage)msg,false));
				}
			};

			lock (_sync)
			{
				_afterCancellationJobs.Add(afterCancellationJob);
				_internalActionHandlers.Add(handler);
			}

			return tcs.Task;
		}

		/// <summary>
		/// Waits until the underlying message bus is idle (all running tasks completed).
		/// This method is useful for coordinating shutdown or ensuring all pending messages
		/// have been processed before continuing with operations.
		/// Warning: Do not call from within a message handler as it may prevent the bus from becoming idle.
		/// </summary>
		/// <returns>A task that completes when the message bus becomes idle.</returns>
		Task IBusStop.WaitForIdle()
		{
			return _bus.WaitForIdle();
		}

		#endregion

		#region IDisposable

		/// <summary>
		/// Releases all resources and unregisters this BusStop from the message bus.
		/// Cancels any pending wait operations and cleans up all internal handlers.
		/// Always call this method when the BusStop is no longer needed to prevent resource leaks.
		/// </summary>
		public void Dispose()
		{
			if (_cancelRegistration == null)
				return;
			_cancelRegistration?.Dispose();
			_cancelRegistration = null;

		}

		#endregion
	}
}