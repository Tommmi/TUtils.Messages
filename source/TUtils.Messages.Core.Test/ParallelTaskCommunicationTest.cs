using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Async;
using TUtils.Common.Common;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Common.Logging.LogMocs;
using TUtils.Messages.Common;
using TUtils.Messages.Common.BusStop;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Messages;
using TUtils.Messages.Common.Queue;
using TUtils.Messages.Core.Common;
using TUtils.Messages.Core.Queue;

namespace TUtils.Messages.Core.Test
{
    [TestClass]
    public class ParallelTaskCommunicationTest
    {
        #region Message Types

        [Serializable]
        public class TaskMessage : IAddressedMessage
        {
            public string SendersTaskName { get; }
            public string Content { get; }
            public int MessageNumber { get; }

            public TaskMessage(IAddress destination, string taskName, string content, int messageNumber)
            {
                Destination = destination;
                SendersTaskName = taskName;
                Content = content;
                MessageNumber = messageNumber;
            }

            public IAddress Destination { get; }
            public IAddress Source { get; set; }
        }

        #endregion

        #region Test Setup

        [TestInitialize]
        public void Initialize()
        {
            this.InitializeConsoleLogging(LogSeverityEnum.INFO);
        }

        #endregion

        #region Test Methods

        [TestMethod]
        [Timeout(15000)]
        public async Task TwoParallelTasksCommunicatingViaMessageBus()
        {
            using var env = new LocalBusEnvironment();
            string taskNameA = "TaskA";
            string taskNameB = "TaskB";


			var taskA_BusStop = await env.AddNewBusStop("bus stop of task A");
            var taskB_BusStop = await env.AddNewBusStop("bus stop of task B");

            // Start parallel tasks (they will terminate when communication is complete)
            var taskA = StartTask(otherAdress: taskB_BusStop.BusStopAddress, otherTaskName: taskNameB, busStop: taskA_BusStop, taskName: taskNameA, env);
            var taskB = StartTask(otherAdress: taskA_BusStop.BusStopAddress, otherTaskName: taskNameA, busStop: taskB_BusStop, taskName: taskNameB, env);

            // Wait for tasks to complete their work
            await Task.WhenAll(taskA, taskB);

            this.Log().LogInfo(() => new { description = "Test completed successfully - both tasks communicated via MessageBus" });

            // Cleanup
            env.CancelSource.Cancel();
        }

        private async Task StartTask(IAddress otherAdress, string otherTaskName, IBusStop busStop, string taskName, LocalBusEnvironment env)
        {
            this.Log().LogInfo(() => new { task = taskName, description = $"{taskName} started and doing background work" });

            // WICHTIG: Erst Handler registrieren, um Race-Condition zu vermeiden
            var waitForMessageTask = busStop.WaitOnMessageToMe<TaskMessage>(timeoutMs: 5000, filter: msg => msg.SendersTaskName == otherTaskName);

            // Simulate background work
            for (int i = 0; i < 3; i++)
            {
                await Task.Delay(500, env.CancelSource.Token);
                this.Log().LogInfo(() => new { task = taskName, iteration = i, description = $"{taskName} doing background work" });
            }

            // Send message to other task
            var message = new TaskMessage(
            otherAdress,
             taskName,
             $"Hello from {taskName}!",
             1);

            busStop.Post(message);
            this.Log().LogInfo(() => new { task = taskName, description = $"{taskName} sent message to {otherTaskName}" });

            // Jetzt auf bereits registrierte Message warten
            var res = await waitForMessageTask;
            Assert.IsFalse(res.TimeoutElapsed, $"{taskName} received no message from {otherTaskName} - Race condition avoided!");
            var msg = res.Value;

            this.Log().LogInfo(() => new
            {
                receiver = taskName,
                sender = msg.SendersTaskName,
                content = msg.Content,
                messageNumber = msg.MessageNumber,
                description = $"{taskName} received message from other task"
            });

            // Continue background work briefly
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(300, env.CancelSource.Token);
                this.Log().LogInfo(() => new { task = taskName, iteration = i + 3, description = $"{taskName} continuing background work" });
            }
        }


        #endregion
    }
}
