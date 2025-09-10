namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Factory interface for creating and managing message queue instances.
	/// 
	/// This interface provides queue lifecycle management with support for
	/// object pooling and resource reuse. It enables efficient queue creation
	/// while minimizing memory allocations and garbage collection pressure
	/// in high-throughput messaging scenarios.
	/// 
	/// Key Benefits:
	/// - Queue object pooling for performance optimization
	/// - Consistent queue configuration across the application
	/// - Resource management and lifecycle control
	/// - Abstraction for different queue implementations
	/// 
	/// Pooling Strategy:
	/// The ReuseQueue method enables efficient resource management by allowing
	/// completed queues to be returned to a pool for later reuse, reducing
	/// the overhead of creating new queue instances.
	/// 
	/// Usage Scenarios:
	/// - High-frequency queue creation in messaging infrastructure
	/// - Temporary queues for request-response patterns
	/// - Dynamic queue allocation for scaling scenarios
	/// - Resource-constrained environments where object pooling is beneficial
	/// </summary>
	public interface IQueueFactory
	{
		/// <summary>
		/// Creates a new queue instance or returns a pooled instance if available.
		/// 
		/// This method provides an efficient way to obtain queue instances,
		/// potentially reusing previously created queues from an internal pool
		/// to minimize object allocation overhead.
		/// </summary>
		/// <returns>A new or recycled IQueue instance ready for use.</returns>
		IQueue Create();
		
		/// <summary>
		/// Returns a queue instance to the pool for potential reuse.
		/// 
		/// This method allows efficient resource management by returning
		/// no longer needed queues to an internal pool. The queue should
		/// be cleared and reset to a clean state before being pooled.
		/// 
		/// The queue should not be used after calling this method.
		/// </summary>
		/// <param name="queue">The queue instance to return to the pool for reuse.</param>
		void ReuseQueue(IQueue queue);
	}
}