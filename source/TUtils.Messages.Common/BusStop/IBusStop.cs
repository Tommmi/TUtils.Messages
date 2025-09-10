using System;
using System.Threading.Tasks;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Messages;

namespace TUtils.Messages.Common.BusStop
{
	/// <summary>
	/// A high-level messaging endpoint that provides typed, request-response communication
	/// capabilities over the underlying MessageBus infrastructure.
	/// 
	/// IBusStop serves as the primary interface for application components to send messages,
	/// register handlers, and participate in distributed messaging scenarios. It abstracts
	/// the complexity of the underlying message bus and provides a clean, typed API for
	/// message-based communication.
	/// 
	/// Core Messaging Concepts:
	/// The IBusStop implements a sophisticated message routing system where messages can be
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
	/// The IBusStop provides sophisticated request-response capabilities:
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
	/// - Always dispose implementations to unregister from MessageBus and clean up resources
	/// - Configure appropriate timeouts based on expected response times
	/// - Use cancellation tokens for graceful shutdown coordination
	/// - Consider message filtering to reduce unnecessary processing
	/// </summary>
	public interface IBusStop
	{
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
		Task<TResponse> Send<TRequest, TResponse>(TRequest request)
			where TRequest : IRequestMessage
			where TResponse : IResponseMessage;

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
		Task<TimeoutResult<TResponse>> SendWithTimeoutAndRetry<TRequest, TResponse>(TRequest request)
			where TRequest : IRequestMessage
			where TResponse : IResponseMessage;

		/// <summary>
		/// Sends a typed request message and waits for a correlated response with default timeout.
		/// Uses the BusStop's configured default timeout value for the request-response cycle.
		/// If no response is received within the timeout, returns a TimeoutResult with TimeoutElapsed = true.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <returns>A TimeoutResult containing either the response or timeout indication.</returns>
		Task<TimeoutResult<TResponse>> SendWithTimeout<TRequest, TResponse>(TRequest request)
			where TRequest : IRequestMessage
			where TResponse : IResponseMessage;

		/// <summary>
		/// Sends a typed request message and waits for a correlated response with specified timeout.
		/// If no response is received within the specified timeout, returns a TimeoutResult with TimeoutElapsed = true.
		/// </summary>
		/// <typeparam name="TRequest">Type of the request message implementing IRequestMessage.</typeparam>
		/// <typeparam name="TResponse">Type of the expected response message implementing IResponseMessage.</typeparam>
		/// <param name="request">The request message to send. RequestId and Source will be set automatically.</param>
		/// <param name="timeoutMs">Maximum time to wait for response in milliseconds.</param>
		/// <returns>A TimeoutResult containing either the response or timeout indication.</returns>
		Task<TimeoutResult<TResponse>> SendWithTimeout<TRequest, TResponse>(TRequest request, long timeoutMs)
			where TRequest : IRequestMessage
			where TResponse : IResponseMessage;

		/// <summary>
		/// Posts a message to the message bus for distribution to all registered handlers.
		/// This is a fire-and-forget operation that delivers the message through multiple routing mechanisms:
		/// - If message implements IAddressedMessage: routed to address-specific handlers
		/// - Always routed to type-specific handlers registered for this message type
		/// - Always routed to broadcast handlers that receive all messages
		/// The source address is automatically set to this BusStop's address for addressed messages.
		/// </summary>
		/// <param name="message">The message to send. Can be any object type.</param>
		void Post(object message);
		
		/// <summary>
		/// Waits indefinitely for a message of the specified type that is addressed to this BusStop.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="filter">Optional filter predicate to select specific messages.</param>
		/// <returns>The first matching message received.</returns>
		Task<TMessage> WaitOnMessageToMe<TMessage>(Func<TMessage, bool> filter) where TMessage : IAddressedMessage;
		
		/// <summary>
		/// Waits indefinitely for any message of the specified type that is addressed to this BusStop.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <returns>The first matching message received.</returns>
		Task<TMessage> WaitOnMessageToMe<TMessage>() where TMessage : IAddressedMessage;
		
		/// <summary>
		/// Waits for a filtered message of the specified type that is addressed to this BusStop with timeout.
		/// This method registers a temporary handler that listens only for messages addressed to this BusStop
		/// and automatically unregisters when the message is received or timeout occurs.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="timeoutMs">Maximum time to wait in milliseconds. Use 0 for infinite wait.</param>
		/// <param name="filter">Predicate to filter specific messages of the given type.</param>
		/// <returns>A TimeoutResult containing either the first matching message or timeout indication.</returns>
		Task<TimeoutResult<TMessage>> WaitOnMessageToMe<TMessage>(long timeoutMs, Func<TMessage, bool> filter) where TMessage : IAddressedMessage;
		
		/// <summary>
		/// Waits for any message of the specified type that is addressed to this BusStop with timeout.
		/// Only receives messages where this BusStop is the destination address.
		/// </summary>
		/// <typeparam name="TMessage">Type of message to wait for, must implement IAddressedMessage.</typeparam>
		/// <param name="timeoutMs">Maximum time to wait in milliseconds.</param>
		/// <returns>A TimeoutResult containing either the message or timeout indication.</returns>
		Task<TimeoutResult<TMessage>> WaitOnMessageToMe<TMessage>(long timeoutMs) where TMessage : IAddressedMessage;
		
		/// <summary>
		/// Gets the unique address of this BusStop used for message routing.
		/// This address is automatically assigned during initialization and serves as the
		/// destination identifier for messages sent to this specific BusStop instance.
		/// </summary>
		IAddress BusStopAddress { get; }
		
		/// <summary>
		/// Gets the underlying MessageBus instance that handles message routing and distribution.
		/// Provides access to low-level bus operations when needed for advanced scenarios.
		/// </summary>
		IMessageBus MessageBus { get; }
		
		/// <summary>
		/// Creates a typed message handler registration for the specified message type.
		/// Returns a fluent interface that allows configuration of filters, cross-BusStop listening,
		/// and handler actions. This is the primary method for registering message handlers.
		/// </summary>
		/// <typeparam name="TMessageType">Type of messages this handler should process.</typeparam>
		/// <returns>A fluent configuration interface for setting up the message handler.</returns>
		IBusStopOn<TMessageType> On<TMessageType>();
		
		/// <summary>
		/// Waits until the underlying message bus is idle (all running tasks completed).
		/// This method is useful for coordinating shutdown or ensuring all pending messages
		/// have been processed before continuing with operations.
		/// Warning: Do not call from within a message handler as it may prevent the bus from becoming idle.
		/// </summary>
		/// <returns>A task that completes when the message bus becomes idle.</returns>
		Task WaitForIdle();
	}
}