using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TUtils.Common.StateMachine;

namespace TUtils.Messages.Core.StateMachine.Common
{
	public abstract class MessageSignalBase<TISignalExecuter,TMessageBase> : Signal<MessageSignalBase<TISignalExecuter, TMessageBase>, TISignalExecuter>
		where TMessageBase:class
	{
		public object Message { get; private set; }

		protected MessageSignalBase(string signalName, object message) : base(signalName)
		{
			Message = message;
		}

		protected abstract void Trigger(TISignalExecuter signalExecuter, object message);

		public sealed override Task Trigger(TISignalExecuter signalExecuter)
		{
			Trigger(signalExecuter, Message);
			return Task.CompletedTask;
		}
	}
}
