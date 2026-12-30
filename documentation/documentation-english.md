# Messaging Framework

## What is TUtils.Messages ?

`TUtils.Messages` connects components through a message bus. Participants can send messages and register handlers independently. A sender need not know which handler processes the message or whether the receiver is in the same process.

The bus is asynchronous. A workflow can use `await` to wait for a filtered message at the point where it needs it. This keeps the workflow readable, although debugging across several asynchronous components can be harder. Complex workflows can still be modeled as state machines.

## What is `TUtils.Messages` for ?

- Communication between tasks, threads, and processes.
- Component and system tests that exercise the same bus inside a process without depending on the network.

The .NET library provides in-process queues and an HTTP transport. Only messages sent over the network need to be serializable for transport.

## Programming

### Requirements

The current NuGet packages and the `Common`, `Core`, and `Core.Test` projects in `source\TUtils.Messages.sln` target .NET 10 (`net10.0`). Building the solution requires the .NET 10 SDK or newer. The separate `TUtils.Messages.Script` web project targets .NET 8 and is not part of the solution.

### Installation

In a .NET 10 project:

```shell
dotnet add package TUtils2.Messages.Core
```

`TUtils2.Messages.Core` brings in `TUtils2.Messages.Common`. Install `TUtils2.Messages.Common` directly if you only need the interfaces.

### Create A Local Bus

`LocalBusEnvironment` creates a `MessageBus` and a default endpoint (`BusStop`). Use `AddNewBusStop` to create more endpoints. Initialize logging first through `TUtils.Common.Logging`, not through the constructor. Example `Program.cs` for a console application:

```csharp
using System;
using System.Threading.Tasks;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Messages;
using TUtils.Messages.Core;

new object().InitializeConsoleLogging(LogSeverityEnum.INFO);

using var env = new LocalBusEnvironment();
var worker = await env.AddNewBusStop("echo");
var registration = worker.On<EchoRequest>().Do((request, _) =>
{
    worker.Post(new EchoResponse(request));
    return Task.CompletedTask;
});

try
{
    var result = await env.BusStop.SendWithTimeout<EchoRequest, EchoResponse>(
        new EchoRequest(worker.BusStopAddress, "hello"));
    if (result.TimeoutElapsed)
        throw new TimeoutException("No echo response.");

    Console.WriteLine(result.Value.Text);
}
finally
{
    registration.Unregister();
    env.CancelSource.Cancel();
}

[Serializable]
public sealed class EchoRequest(IAddress destination, string text) : IRequestMessage
{
    public IAddress Destination { get; } = destination;
    public IAddress Source { get; set; } = null!;
    public long RequestId { get; set; }
    public string Text { get; } = text;
}

[Serializable]
public sealed class EchoResponse(EchoRequest request) : IResponseMessage
{
    public IAddress Destination { get; } = request.Source;
    public IAddress Source { get; set; } = null!;
    public long RequestId { get; set; } = request.RequestId;
    public string Text { get; } = request.Text;
}
```

`MessageBus` passes object references in-process without copying or serializing them. Receivers should not mutate received messages. `BusProxy` represents a remote bus. If the default setup is not suitable, construct `MessageBus` with your own dependencies.

### Send Messages

Send through an `IBusStop` to have it set the source address. `Post` sets `Source` for any `IAddressedMessage` but does not wait for a reply. Enqueuing directly through `Bus.SendPort` does not set the source address.

| Method | Behavior |
| --- | --- |
| `Send<TRequest, TResponse>` | Sends a request and waits for a matching reply without a timeout of its own. |
| `SendWithTimeout<TRequest, TResponse>` | Sends once. Uses the bus stop's timeout (20 seconds by default locally) or an explicit `timeoutMs`. |
| `SendWithTimeoutAndRetry<TRequest, TResponse>` | Can resend a request after a timeout within the configured time budget. The receiver must be able to handle retries. |

The `Send` methods set `RequestId` and `Source` on the request. The reply must target that source address and carry the same `RequestId`. When using the timeout variants, check `TimeoutElapsed` before reading `Value`.

In an in-process queue, messages with lower `IPrioMessage.Priority` values are dequeued first. Messages without `IPrioMessage` use priority 200.

### Receive Messages

#### 1. Register a message handler

`On<TMessage>().Do(...)` registers an asynchronous handler, as in the local example. Use `FilteredBy(...)` to narrow the selection. By default, the handler receives matching addressed messages sent to its own `BusStopAddress`. `IncludingMessagesToOtherBusStops()` also subscribes to matching messages addressed to other bus stops. `Do` returns a registration you can remove with `Unregister()`.

#### 2. Await

`WaitOnMessageToMe<TMessage>` waits for a matching message addressed to the local bus stop. If your own `Post` triggers the reply, register the wait before sending. Replace the `SendWithTimeout` call in the local example with:

```csharp
var request = new EchoRequest(worker.BusStopAddress, "hello") { RequestId = 1 };
var pending = env.BusStop.WaitOnMessageToMe<EchoResponse>(
    timeoutMs: 2_000, filter: response => response.RequestId == request.RequestId);
env.BusStop.Post(request);
var result = await pending;
```

### WaitForIdle()

On a local `MessageBus`, `await busStop.WaitForIdle()` waits until the number of tracked handler tasks is below the configured threshold (`LocalBusEnvironment`: 5). This is not a concurrency limit or a guarantee that the queue is empty or that all handlers have completed. Do not call it from a handler on the same bus.

### Creating a global bus

`ServerStandardEnvironment` and `ClientStandardEnvironment` connect local buses over HTTP. Put the `EchoRequest` and `EchoResponse` types above in a shared assembly that uses `TUtils2.Messages.Common` and is referenced by both programs. Network message types need `[Serializable]` and must not implement `ISerializable`. Pass the same `rootAssemblies` on both sides: the shared assembly for your message types and `Core` for the internal protocol messages.

#### Server

```csharp
using System;
using System.Threading.Tasks;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Core;

new object().InitializeConsoleLogging(LogSeverityEnum.INFO);

var env = new ServerStandardEnvironment(
    timeoutForLongPollingRequest: 20_000,
    rootAssemblies: [typeof(EchoRequest).Assembly, typeof(SimpleHttpServer).Assembly]);
using var httpServer = new SimpleHttpServer(env.NetServer, env.CancellationToken, listenPort: 8097);
env.BusStop.On<EchoRequest>().Do((request, _) =>
{
    env.BusStop.Post(new EchoResponse(request));
    return Task.CompletedTask;
});

if (!await httpServer.StartAndWait(TimeSpan.FromSeconds(10)))
    throw new TimeoutException("HTTP server did not start.");

Console.WriteLine($"Server BusStop address: {env.BusStop.BusStopAddress}");
await httpServer.WaitForTermination();
```

`SimpleHttpServer` defaults to a 10 MiB request-body limit and 100 concurrently processed requests. The listener first tries to bind to all interfaces, which can require a URL reservation or appropriate permissions on Windows. The example uses HTTP without TLS or authentication. Do not expose it directly on an untrusted network.

#### Client-PC

Pass the bus stop address printed by the server as a single command-line argument. Quote the address if it contains spaces. This address is distinct from the HTTP URL. If the server is on another machine, replace `localhost` with its hostname.

```csharp
using System;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Core;
using TUtils.Messages.Core.Common;

if (args.Length != 1)
    throw new ArgumentException("Pass the server BusStop address as one argument.");

new object().InitializeConsoleLogging(LogSeverityEnum.INFO);

var serverAddress = new Address(args[0]);
using var env = new ClientStandardEnvironment(
    clientUri: Guid.NewGuid().ToString("N"),
    additionalConfiguration: null,
    diconnectedRetryIntervallTimeMs: 30_000,
    rootAssemblies: [typeof(EchoRequest).Assembly, typeof(SimpleHttpServer).Assembly]);

try
{
    await env.ConnectToServer(new Uri("http://localhost:8097"));
    var result = await env.BusStop.SendWithTimeoutAndRetry<EchoRequest, EchoResponse>(
        new EchoRequest(serverAddress, "hello over HTTP"));
    if (result.TimeoutElapsed)
        throw new TimeoutException("No echo response.");

    Console.WriteLine(result.Value.Text);
}
finally
{
    env.CancelSource.Cancel();
}
```

### State machines

The abstract classes `MessageStateMachineBase` and `MessageSignalBase` in `TUtils.Messages.Core.StateMachine.Common` connect messages to the state machine in `TUtils2.Common`. `Trigger(message)` uses `CreateSignalFromMessage` to create a signal and passes it to the state machine. The application can call `Trigger` from its bus stop handler.
