using System;
using System.Threading;
using System.Threading.Tasks;

namespace TUtils.Messages.Common.BusStop
{
	/// <summary>
	/// Fluent interface for configuring typed message handlers on a BusStop.
	/// 
	/// This interface provides a chainable API for setting up message handlers with various
	/// configuration options including filtering, cross-BusStop listening, and handler registration.
	/// It follows the fluent builder pattern to create expressive and readable handler configurations.
	/// 
	/// The fluent interface allows you to:
	/// - Filter messages based on custom predicates
	/// - Enable cross-BusStop message listening for broadcast-like behavior
	/// - Register typed async handlers with cancellation support
	/// 
	/// Message Routing Context:
	/// By default, handlers registered through this interface only receive messages where:
	/// 1. The message type matches TMessageType
	/// 2. The message is either addressed to this BusStop or sent without specific addressing
	/// 
	/// The IncludingMessagesToOtherBusStops() modifier changes this behavior to also receive
	/// messages that are specifically addressed to other BusStops, enabling monitoring and
	/// cross-cutting concerns across the entire message bus.
	/// 
	/// Usage Pattern:
	/// The typical usage follows this pattern:
	/// busStop.On&lt;MessageType&gt;()
	///   .IncludingMessagesToOtherBusStops()  // Optional: listen to all instances
	///   .FilteredBy(msg => condition)        // Optional: add filtering
	///   .Do(async (msg, token) => { ... });  // Required: register handler
	/// 
	/// Examples:
	/// 
	/// Simple typed handler:
	/// <code>
	/// busStop.On&lt;OrderMessage&gt;()
	///   .Do(async (order, cancellationToken) => {
	///       await ProcessOrder(order);
	///   });
	/// </code>
	/// 
	/// Filtered handler:
	/// <code>
	/// busStop.On&lt;StatusUpdate&gt;()
	///   .FilteredBy(status => status.Priority >= Priority.High)
	///   .Do(async (status, cancellationToken) => {
	///       await SendAlertEmail(status);
	///   });
	/// </code>
	/// 
	/// Cross-BusStop monitoring:
	/// <code>
	/// logger.On&lt;AuditMessage&gt;()
	///   .IncludingMessagesToOtherBusStops()
	///   .Do(async (audit, cancellationToken) => {
	///       await WriteToAuditLog(audit);
	///   });
	/// </code>
	/// 
	/// Complex configuration:
	/// <code>
	/// var registration = busStop.On&lt;DataEvent&gt;()
	///   .IncludingMessagesToOtherBusStops()
	///   .FilteredBy(evt => evt.Source == "CriticalSystem")
	///   .Do(async (evt, cancellationToken) => {
	///       await HandleCriticalSystemEvent(evt);
	///   });
	/// 
	/// // Later, when no longer needed:
	/// registration.Unregister();
	/// </code>
	/// 
	/// Thread Safety:
	/// - All methods are thread-safe and can be called from multiple threads
	/// - Handler registration is atomic and thread-safe
	/// - Registered handlers may be called concurrently for different messages
	/// 
	/// Lifecycle Management:
	/// - Handlers remain active until explicitly unregistered or BusStop is disposed
	/// - Use the returned IHandlerRegistration to unregister when no longer needed
	/// - Automatic cleanup occurs when BusStop or MessageBus is disposed
	/// </summary>
	/// <typeparam name="TMessageType">The type of message this handler configuration is for.</typeparam>
	public interface IBusStopOn<TMessageType>
	{
		/// <summary>
		/// Registers the actual message handler and completes the fluent configuration.
		/// This is the terminal method of the fluent chain that creates the handler registration.
		/// 
		/// The provided handler function will be called asynchronously for each matching message
		/// that passes through the message bus. The handler receives the strongly-typed message
		/// and a cancellation token for cooperative cancellation.
		/// 
		/// Handler Execution:
		/// - Handlers are executed asynchronously and may run concurrently
		/// - Each message instance is processed by all matching handlers
		/// - Exceptions in handlers are logged but don't affect other handlers
		/// - Cancellation token is tied to BusStop/MessageBus lifecycle
		/// 
		/// Example:
		/// <code>
		/// var registration = busStop.On&lt;PaymentReceived&gt;()
		///   .Do(async (payment, cancellationToken) => {
		///       // Validate payment
		///       if (await ValidatePayment(payment, cancellationToken))
		///       {
		///           await UpdateAccountBalance(payment.AccountId, payment.Amount);
		///           await SendConfirmationEmail(payment.CustomerEmail);
		///       }
		///   });
		/// </code>
		/// </summary>
		/// <param name="handler">
		/// Async function to handle the message. Receives the typed message and cancellation token.
		/// Should be designed to handle concurrent execution and use the cancellation token appropriately.
		/// </param>
		/// <returns>
		/// IHandlerRegistration that can be used to unregister the handler when no longer needed.
		/// Keep this reference if you need to dynamically remove the handler later.
		/// </returns>
		IHandlerRegistration Do(Func<TMessageType, CancellationToken, Task> handler);
		
		/// <summary>
		/// Configures this handler to receive messages addressed to other BusStops in addition
		/// to messages addressed to this BusStop. This enables monitoring, auditing, and 
		/// cross-cutting concerns that need to observe all message traffic.
		/// 
		/// Normal Behavior vs. Cross-BusStop Listening:
		/// - Normal: Only receives messages addressed to this BusStop or unaddressed messages
		/// - With IncludingMessagesToOtherBusStops: Receives ALL messages of the specified type,
		///   regardless of their destination address
		/// 
		/// Use Cases:
		/// - Logging and auditing all messages of a certain type
		/// - Monitoring system for observing message patterns
		/// - Cross-cutting concerns like security validation
		/// - Debugging and development diagnostics
		/// 
		/// Performance Consideration:
		/// - Use judiciously as it increases the number of handlers called per message
		/// - Consider filtering to reduce unnecessary processing
		/// - Ideal for infrastructure concerns rather than business logic
		/// 
		/// Example:
		/// <code>
		/// // Audit logger that captures all security-related messages
		/// auditLogger.On&lt;SecurityEvent&gt;()
		///   .IncludingMessagesToOtherBusStops()  // Hear all security events
		///   .FilteredBy(evt => evt.Severity >= SecurityLevel.Warning)
		///   .Do(async (evt, token) => {
		///       await WriteSecurityAuditLog(evt);
		///   });
		/// </code>
		/// </summary>
		/// <returns>The same IBusStopOn instance to enable method chaining.</returns>
		IBusStopOn<TMessageType> IncludingMessagesToOtherBusStops();
		
		/// <summary>
		/// Adds a filter predicate that messages must satisfy to be processed by this handler.
		/// Only messages that pass the filter condition will be delivered to the final handler.
		/// This enables selective message processing and reduces unnecessary handler executions.
		/// 
		/// Filter Execution:
		/// - Filters are evaluated synchronously before handler execution
		/// - Multiple filters can be chained and all must return true
		/// - Filters should be lightweight and avoid blocking operations
		/// - Exceptions in filters will prevent handler execution for that message
		/// 
		/// Performance Benefits:
		/// - Reduces CPU usage by avoiding unnecessary handler executions
		/// - Enables early rejection of irrelevant messages
		/// - Particularly useful with IncludingMessagesToOtherBusStops()
		/// 
		/// Filter Design Guidelines:
		/// - Keep filter logic simple and fast
		/// - Avoid database calls or network operations in filters
		/// - Use immutable message properties for filtering
		/// - Consider null safety when accessing message properties
		/// 
		/// Example:
		/// <code>
		/// // Process only high-priority orders from premium customers
		/// orderProcessor.On&lt;OrderMessage&gt;()
		///   .FilteredBy(order => order.Priority >= OrderPriority.High)
		///   .FilteredBy(order => order.Customer?.IsPremium == true)
		///   .Do(async (order, token) => {
		///       await ProcessPriorityOrder(order);
		///   });
		/// </code>
		/// 
		/// Multiple Filters Example:
		/// <code>
		/// // Monitor errors from specific services during business hours
		/// errorMonitor.On&lt;ErrorMessage&gt;()
		///   .IncludingMessagesToOtherBusStops()
		///   .FilteredBy(err => err.Source.StartsWith("CriticalService"))
		///   .FilteredBy(err => IsBusinessHours(err.Timestamp))
		///   .FilteredBy(err => err.Severity >= ErrorLevel.Warning)
		///   .Do(async (err, token) => {
		///       await NotifyOperationsTeam(err);
		///   });
		/// </code>
		/// </summary>
		/// <param name="filter">
		/// Predicate function that determines whether a message should be processed.
		/// Receives the typed message and returns true if the message should be handled.
		/// Should be fast, deterministic, and side-effect free.
		/// </param>
		/// <returns>The same IBusStopOn instance to enable method chaining.</returns>
		IBusStopOn<TMessageType> FilteredBy(Func<TMessageType, bool> filter);
	}
}