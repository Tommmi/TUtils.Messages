namespace TUtils.Messages.Common.Queue.messages
{
	/// <summary>
	/// Protocol interface for creating queue-related messages in network communication scenarios.
	/// 
	/// This interface defines the contract for creating protocol messages used in
	/// distributed queue operations, particularly for network-based queue communication
	/// where queue operations must be serialized and transmitted over network boundaries.
	/// 
	/// Network Queue Protocol:
	/// In distributed messaging scenarios, queue operations like Enqueue need to be
	/// converted into protocol messages that can be transmitted over network connections.
	/// This interface provides the abstraction for creating such protocol messages.
	/// 
	/// Usage Context:
	/// - NetServer implementations for handling remote queue requests
	/// - BusProxy instances that represent remote message buses
	/// - Queue bridging scenarios where operations cross network boundaries
	/// - Protocol message factories for standardized network communication
	/// 
	/// Implementation Responsibilities:
	/// - Create properly formatted protocol messages for queue operations
	/// - Ensure message correlation through queue IDs
	/// - Handle message serialization compatibility across network boundaries
	/// </summary>
	public interface IQueueEntryProtocol
	{
		/// <summary>
		/// Creates an enqueue request message for network transmission.
		/// 
		/// This method constructs a protocol message that represents an enqueue
		/// operation, allowing local queue operations to be transmitted to remote
		/// queue implementations over network boundaries.
		/// </summary>
		/// <param name="queueId">Unique identifier for the target queue.</param>
		/// <param name="message">The message payload to be enqueued.</param>
		/// <returns>A protocol message representing the enqueue request.</returns>
		IEnqueueRequest CreateEnqueueRequest(long queueId, object message);
	}
}