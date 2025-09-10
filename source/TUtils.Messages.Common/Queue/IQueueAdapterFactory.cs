using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Factory interface for creating queue adapter instances that combine
	/// separate entry and exit endpoints into a unified IQueueTail interface.
	/// 
	/// This factory enables the creation of adapter objects that can bridge
	/// different queue implementations or add cross-cutting functionality
	/// like encryption, reliability, or network transport to existing queues.
	/// 
	/// Adapter Pattern Benefits:
	/// - Combines disparate queue endpoints into unified interfaces
	/// - Enables layering of queue functionality (encryption, retry, etc.)
	/// - Supports queue bridging across different implementations
	/// - Allows wrapping existing queues with additional behavior
	/// 
	/// Common Adapter Scenarios:
	/// - Reliability adapters that add retry logic to unreliable queues
	/// - Security adapters that add encryption/decryption capabilities
	/// - Network adapters that bridge local and remote queue implementations
	/// - Monitoring adapters that add logging and metrics collection
	/// 
	/// Usage Pattern:
	/// The factory takes separate entry and exit endpoints and combines them
	/// into a single IQueueTail that can intercept, transform, or enhance
	/// the queue operations while maintaining the standard queue interface.
	/// </summary>
	public interface IQueueAdapterFactory
	{
		/// <summary>
		/// Creates a queue adapter that combines the provided entry and exit endpoints
		/// into a unified IQueueTail interface with potential additional functionality.
		/// 
		/// This method enables the creation of adapter instances that can wrap,
		/// enhance, or bridge different queue implementations. The adapter typically
		/// intercepts enqueue/dequeue operations to add features like reliability,
		/// security, or network transport.
		/// </summary>
		/// <param name="queueEntry">The entry endpoint for enqueueing operations to be wrapped.</param>
		/// <param name="queueExit">The exit endpoint for dequeuing operations to be wrapped.</param>
		/// <returns>A new IQueueTail adapter instance that wraps the provided endpoints.</returns>
		IQueueTail Create(
			IQueueEntry queueEntry,
			IQueueExit queueExit);
	}
}
