using System.Threading.Tasks;

namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Represents the input endpoint of a message queue for enqueueing operations.
	/// 
	/// This interface defines the producer side of queue operations, allowing
	/// messages to be added to a queue asynchronously. It follows the single
	/// responsibility principle by focusing solely on message input operations.
	/// 
	/// Key Characteristics:
	/// - Asynchronous operations using Task-based API
	/// - Type-agnostic message handling (accepts any object)
	/// - Fire-and-forget semantics with async confirmation
	/// - No built-in flow control or backpressure mechanisms at interface level
	/// 
	/// Usage Scenarios:
	/// - Message producers that need to send messages without queue management
	/// - MessageBus SendPort implementation for message distribution  
	/// - Queue adapters that transform or route messages to other queues
	/// - Component integration where only message sending capability is needed
	/// 
	/// Implementation Considerations:
	/// - Must handle serialization if queue crosses process boundaries
	/// - Should provide appropriate error handling for queue full conditions
	/// - May implement batching or buffering for performance optimization
	/// - Thread safety is required for concurrent access from multiple producers
	/// </summary>
	public interface IQueueEntry
	{
		/// <summary>
		/// Asynchronously enqueues a message into the queue.
		/// 
		/// This method accepts any object type as a message, allowing for flexible
		/// message passing between components. The implementation is responsible
		/// for any necessary serialization, validation, or transformation.
		/// 
		/// The operation is asynchronous and the returned task completes when
		/// the message has been successfully queued, though it doesn't guarantee
		/// that the message has been processed by consumers.
		/// </summary>
		/// <param name="msg">The message object to enqueue. Can be any serializable object.</param>
		/// <returns>A task that completes when the message has been successfully enqueued.</returns>
		/// <exception cref="InvalidOperationException">May be thrown if the queue is closed or disposed.</exception>
		/// <exception cref="ArgumentException">May be thrown if the message cannot be serialized or is invalid.</exception>
		Task Enqueue(object msg);
	}
}
