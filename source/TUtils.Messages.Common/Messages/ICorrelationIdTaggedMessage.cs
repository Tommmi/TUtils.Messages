using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TUtils.Messages.Common.Common;

namespace TUtils.Messages.Common.Messages
{
	public interface ICorrelationIdTaggedMessage
	{
		long CorrelationId { get; }
	}
}
