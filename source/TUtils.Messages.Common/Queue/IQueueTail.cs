using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TUtils.Messages.Common.Queue
{
	/// <summary>
	/// Represents a tail of a bi-directional queue
	/// </summary>
	public interface IQueueTail : IQueueEntry, IQueueExit
	{
	}
}
