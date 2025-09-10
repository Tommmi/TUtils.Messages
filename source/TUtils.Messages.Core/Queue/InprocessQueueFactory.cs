using System.Collections.Generic;
using System.Threading;
using TUtils.Messages.Common.Queue;

namespace TUtils.Messages.Core.Queue
{
	/// <summary>
	/// High-performance factory for creating and pooling in-process message queues.
	/// 
	/// This implementation provides efficient queue management through object pooling,
	/// reducing garbage collection pressure and improving performance in high-throughput
	/// messaging scenarios. It creates InProcessQueue instances optimized for local
	/// in-process communication with proper cancellation support.
	/// 
	/// Key Features:
	/// - Object pooling for performance optimization
	/// - Thread-safe pool management with concurrent access support
	/// - Cancellation token integration for graceful shutdown
	/// - Memory-efficient queue reuse strategy
	/// 
	/// Performance Benefits:
	/// - Reduces object allocations through queue pooling
	/// - Minimizes GC pressure in high-frequency queue scenarios
	/// - Provides consistent queue configuration across instances
	/// - Optimized for local in-process messaging patterns
	/// 
	/// Pooling Behavior:
	/// - Create() first checks pool for available instances before creating new ones
	/// - ReuseQueue() clears and returns queues to pool for later reuse
	/// - Thread-safe pool access ensures correct behavior under concurrency
	/// - Pool size is implicitly managed based on usage patterns
	/// </summary>
	public class InprocessQueueFactory : IQueueFactory
	{
		private readonly CancellationToken _cancellationToken;

		private readonly List<InProcessQueue.InProcessQueue> _queuePool = new List<InProcessQueue.InProcessQueue>();
		private readonly object _lock = new object();

		public InprocessQueueFactory(CancellationToken cancellationToken)
		{
			_cancellationToken = cancellationToken;
		}

		public void ReuseQueue(IQueue queue)
		{
			var item = queue as InProcessQueue.InProcessQueue;
			if (item != null)
			{
				item.Clear();

				lock (_lock)
				{
					_queuePool.Add(item);
				}
			}
		}

		public IQueue Create()
		{
			lock (_lock)
			{
				var lastIdx = _queuePool.Count - 1;
				if (lastIdx >= 0)
				{
					var queue = _queuePool[lastIdx];
					_queuePool.RemoveAt(lastIdx);
					return queue;
				}
			}

			return new InProcessQueue.InProcessQueue(_cancellationToken);
		}
	}
}