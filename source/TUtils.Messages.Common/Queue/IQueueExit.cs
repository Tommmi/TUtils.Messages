using System.Threading.Tasks;
using TUtils.Messages.Common.Common;

namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Represents the output endpoint of a message queue for dequeuing operations.
	/// 
	/// This interface defines the consumer side of queue operations, providing
	/// methods to retrieve messages from a queue. It supports both blocking and
	/// non-blocking operations with timeout handling for robust message consumption.
	/// 
	/// Key Features:
	/// - Asynchronous dequeuing with indefinite and timeout-based waiting
	/// - Non-blocking peek operation for queue inspection without removal
	/// - Timeout support with explicit TimeoutResult for clear timeout handling
	/// - Type-agnostic message retrieval (returns object, requiring casting)
	/// 
	/// Dequeue Behavior:
	/// - Dequeue() waits indefinitely until a message is available
	/// - Dequeue(timeout) waits for specified time, returns TimeoutResult
	/// - Peek() returns next message without removing it from queue
	/// - All operations respect queue ordering (typically FIFO)
	/// 
	/// Usage Patterns:
	/// - Message consumers that process messages from queues
	/// - Background services that monitor queues for incoming work
	/// - Request-response handlers waiting for specific response messages
	/// - Queue monitoring and diagnostic tools using Peek()
	/// 
	/// Thread Safety:
	/// Implementations must ensure thread-safe access, allowing multiple
	/// concurrent consumers to safely dequeue from the same queue.
	/// </summary>
	public interface IQueueExit
	{
		/// <summary>
		/// Asynchronously dequeues the next message from the queue, waiting indefinitely.
		/// 
		/// This method blocks until a message becomes available in the queue.
		/// It's suitable for scenarios where the consumer should wait for messages
		/// without any time constraints.
		/// </summary>
		/// <returns>A task that completes with the next available message from the queue.</returns>
		/// <exception cref="InvalidOperationException">Thrown if the queue is closed or disposed.</exception>
		/// <exception cref="OperationCanceledException">Thrown if the operation is cancelled via cancellation token.</exception>
		Task<object> Dequeue();
		
		/// <summary>
		/// Asynchronously dequeues the next message from the queue with a specified timeout.
		/// 
		/// This method waits for a message up to the specified timeout duration.
		/// If no message becomes available within the timeout period, returns
		/// a TimeoutResult indicating the timeout condition.
		/// </summary>
		/// <param name="timeoutMs">Maximum time to wait for a message in milliseconds.</param>
		/// <returns>A TimeoutResult containing either the message or timeout indication.</returns>
		/// <exception cref="ArgumentException">Thrown if timeoutMs is negative.</exception>
		/// <exception cref="InvalidOperationException">Thrown if the queue is closed or disposed.</exception>
		Task<TimeoutResult<object>> Dequeue(int timeoutMs);
		
		/// <summary>
		/// Returns the next message from the queue without removing it.
		/// 
		/// This non-blocking operation allows inspection of the next message
		/// without consuming it. Returns null if no messages are available.
		/// The message remains in the queue for subsequent Dequeue operations.
		/// 
		/// Note: This operation is typically not thread-safe across concurrent
		/// Peek and Dequeue operations, as the peeked message may be consumed
		/// by another thread between Peek and subsequent operations.
		/// </summary>
		/// <returns>The next message in the queue, or null if the queue is empty.</returns>
		/// <exception cref="InvalidOperationException">Thrown if the queue is closed or disposed.</exception>
		object Peek();
	}
}