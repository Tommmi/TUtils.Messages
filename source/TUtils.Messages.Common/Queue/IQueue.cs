namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Represents a bidirectional message queue with separate entry and exit endpoints.
	/// 
	/// This interface provides a clean separation of concerns by exposing distinct
	/// interfaces for enqueueing (IQueueEntry) and dequeuing (IQueueExit) operations.
	/// This design enables flexible queue architectures where different components
	/// may only need access to specific queue operations.
	/// 
	/// Key Design Benefits:
	/// - Principle of least privilege: components get only needed queue access
	/// - Clear API separation between producer and consumer interfaces
	/// - Enables queue adapters and decorators that can selectively wrap functionality
	/// - Supports complex queue topologies and routing scenarios
	/// 
	/// Usage Patterns:
	/// - Message producers typically only need IQueueEntry access
	/// - Message consumers typically only need IQueueExit access  
	/// - Queue managers and brokers use the full IQueue interface
	/// - Adapters can implement IQueueTail (both Entry and Exit) for bridging
	/// 
	/// Thread Safety:
	/// Implementations must ensure thread-safe access to both Entry and Exit endpoints,
	/// allowing concurrent enqueueing and dequeuing operations from multiple threads.
	/// </summary>
	public interface IQueue
	{
		/// <summary>
		/// Gets the entry endpoint for enqueueing messages into this queue.
		/// Used by message producers to send messages into the queue.
		/// </summary>
		IQueueEntry Entry { get; }
		
		/// <summary>
		/// Gets the exit endpoint for dequeuing messages from this queue.
		/// Used by message consumers to receive messages from the queue.
		/// </summary>
		IQueueExit Exit { get; }
	}
}