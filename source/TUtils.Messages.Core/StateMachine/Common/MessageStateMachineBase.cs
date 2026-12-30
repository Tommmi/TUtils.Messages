using System.Threading.Tasks;
using TUtils.Common.StateMachine;

namespace TUtils.Messages.Core.StateMachine.Common;

public abstract class MessageStateMachineBase<TISignalExecuter, TMessageBase, TStateBase, TContext> 
	: StateMachine<TStateBase, MessageSignalBase<TISignalExecuter, TMessageBase>, TContext, TISignalExecuter>
	where TMessageBase:class
	where TStateBase : State<TStateBase, MessageSignalBase<TISignalExecuter, TMessageBase>, TContext, TISignalExecuter>, TISignalExecuter
{
	/// <inheritdoc />
	public MessageStateMachineBase(string stateMachineName)
		: base(stateMachineName)
	{
	}

	public Task Trigger(TMessageBase message)
	{
		return base.Trigger(CreateSignalFromMessage(message));
	}

	protected abstract MessageSignalBase<TISignalExecuter, TMessageBase> CreateSignalFromMessage(TMessageBase message);

}