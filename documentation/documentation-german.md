# Messaging Framework

## Was ist TUtils.Messages ?

`TUtils.Messages` verbindet Komponenten über einen Nachrichtenbus. Alle Teilnehmer können unabhängig voneinander Nachrichten senden und sich für Nachrichten registrieren. Der Sender muss keinen konkreten Handler kennen. Das erleichtert es, zum Beispiel neue Komponenten als Plug-ins hinzuzufügen.

Der Bus arbeitet asynchron. Ein Ablauf kann mit `await` an der Stelle auf eine gefilterte Nachricht warten, an der er sie benötigt. Das macht zusammenhängende Abläufe lesbarer, auch wenn die Fehlersuche über mehrere asynchron kommunizierende Komponenten hinweg schwieriger sein kann. Komplexe Abläufe lassen sich weiterhin als Zustandsautomaten modellieren.

## Wozu eignet sich TUtils.Messages ?

- Für die Kommunikation zwischen Tasks, Threads und Prozessen.
- Für Komponenten- und Systemtests, die denselben Bus innerhalb eines Prozesses statt über das Netzwerk verwenden.

Die .NET-Bibliothek bietet In-Process-Queues und einen HTTP-Transport. Nur Nachrichten, die den Prozess über das Netzwerk verlassen, müssen für den Transport serialisierbar sein.

## Programmierung

### Voraussetzungen

Die aktuellen NuGet-Pakete und die Projekte `Common`, `Core` und `Core.Test` in `source\TUtils.Messages.sln` zielen auf .NET 10 (`net10.0`). Zum Bauen wird das .NET-10-SDK oder neuer benötigt. Das separate Webprojekt `TUtils.Messages.Script` zielt auf .NET 8 und gehört nicht zur Solution.

### Einbindung

In einem .NET-10-Projekt:

```shell
dotnet add package TUtils2.Messages.Core
```

`TUtils2.Messages.Core` bringt `TUtils2.Messages.Common` mit. Wer nur die Schnittstellen benötigt, kann `TUtils2.Messages.Common` direkt installieren.

### Lokalen Bus erzeugen

`LocalBusEnvironment` erstellt einen `MessageBus` und einen Standard-Endpunkt (`BusStop`). Weitere Endpunkte gibt es über `AddNewBusStop`. Das Logging wird vorher über `TUtils.Common.Logging` initialisiert, nicht über den Konstruktor. Beispiel für `Program.cs` einer Konsolenanwendung:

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

`MessageBus` gibt Nachrichten innerhalb des Prozesses als Objektreferenzen weiter, ohne sie zu kopieren oder zu serialisieren. Empfänger sollten das empfangene Objekt nicht verändern. `BusProxy` ist dagegen der lokale Stellvertreter eines entfernten Busses. Wenn die Standardkonfiguration nicht passt, lässt sich `MessageBus` mit eigenen Abhängigkeiten instanziieren.

### Messages senden

Sende über einen `IBusStop`, wenn der BusStop die Quelladresse setzen soll. `Post` setzt `Source` für jede `IAddressedMessage`, wartet aber nicht auf eine Antwort. Beim direkten Schreiben in `Bus.SendPort` erfolgt diese Adressvergabe nicht.

| Methode | Verhalten |
| --- | --- |
| `Send<TRequest, TResponse>` | Sendet eine Anfrage und wartet ohne eigenes Zeitlimit auf die passende Antwort. |
| `SendWithTimeout<TRequest, TResponse>` | Sendet einmal. Verwendet das Zeitlimit des BusStops (lokal standardmäßig 20 Sekunden) oder ein explizites `timeoutMs`. |
| `SendWithTimeoutAndRetry<TRequest, TResponse>` | Kann eine Anfrage nach einem Timeout innerhalb des konfigurierten Zeitbudgets erneut senden. Der Empfänger muss mit Wiederholungen umgehen können. |

Die `Send`-Methoden setzen `RequestId` und `Source` der Anfrage. Die Antwort muss an diese Quelladresse gerichtet sein und dieselbe `RequestId` tragen. Prüfe bei den Timeout-Varianten `TimeoutElapsed`, bevor du `Value` liest.

In der In-Process-Queue werden Nachrichten mit niedrigerem `IPrioMessage.Priority` zuerst entnommen. Ohne `IPrioMessage` gilt Priorität 200.

### Messages empfangen

#### 1. Messagehandler registrieren

`On<TMessage>().Do(...)` registriert einen asynchronen Handler, wie im lokalen Beispiel. Mit `FilteredBy(...)` lässt sich die Auswahl einschränken. Standardmäßig empfängt der Handler passende adressierte Nachrichten für die eigene `BusStopAddress`. `IncludingMessagesToOtherBusStops()` erweitert die Registrierung auf passende Nachrichten für andere Adressen. `Do` gibt eine Registrierung zurück, die sich mit `Unregister()` entfernen lässt.

#### 2. Await

`WaitOnMessageToMe<TMessage>` wartet auf eine passende Nachricht an die eigene Adresse. Wird die Antwort durch einen eigenen `Post` ausgelöst, muss das Warten vorher registriert werden. Die folgenden Zeilen ersetzen den `SendWithTimeout`-Aufruf im lokalen Beispiel:

```csharp
var request = new EchoRequest(worker.BusStopAddress, "hello") { RequestId = 1 };
var pending = env.BusStop.WaitOnMessageToMe<EchoResponse>(
    timeoutMs: 2_000, filter: response => response.RequestId == request.RequestId);
env.BusStop.Post(request);
var result = await pending;
```

### WaitForIdle()

`await busStop.WaitForIdle()` wartet beim lokalen `MessageBus`, bis die Zahl der erfassten Handler-Tasks unter der konfigurierten Schwelle liegt (`LocalBusEnvironment`: 5). Das ist weder ein Parallelitätslimit noch eine Garantie dafür, dass die Queue leer ist oder alle Handler fertig sind. Rufe die Methode nicht aus einem Handler desselben Busses auf.

### Einen globalen Bus erzeugen

`ServerStandardEnvironment` und `ClientStandardEnvironment` verbinden lokale Busse über HTTP. Lege die Typen `EchoRequest` und `EchoResponse` aus dem Beispiel in eine gemeinsame Assembly, die `TUtils2.Messages.Common` verwendet und die beide Programme referenzieren. Netzwerk-Nachrichtentypen benötigen `[Serializable]` und dürfen `ISerializable` nicht implementieren. Übergib auf beiden Seiten dieselben `rootAssemblies`: die gemeinsame Assembly für deine Nachrichtentypen und `Core` für interne Protokollnachrichten.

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

`SimpleHttpServer` begrenzt standardmäßig den Request-Body auf 10 MiB und die gleichzeitige Verarbeitung auf 100 Anfragen. Der Listener versucht zunächst, an alle Schnittstellen zu binden; unter Windows kann dafür eine URL-Reservierung oder eine entsprechende Berechtigung nötig sein. Das Beispiel verwendet HTTP ohne TLS oder Authentifizierung. Setze es nicht direkt in einem nicht vertrauenswürdigen Netz ein.

#### Client-PC

Übergib die vom Server ausgegebene BusStop-Adresse als ein Kommandozeilenargument, bei Leerzeichen in Anführungszeichen. Sie ist nicht mit der HTTP-URL identisch. Für einen Server auf einem anderen Rechner ersetze `localhost` in der URL durch dessen Hostnamen.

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

### Zustandsautomaten

Die abstrakten Klassen `MessageStateMachineBase` und `MessageSignalBase` in `TUtils.Messages.Core.StateMachine.Common` verbinden Nachrichten mit dem Zustandsautomaten aus `TUtils2.Common`: `Trigger(message)` erzeugt über `CreateSignalFromMessage` ein Signal und reicht es an den Automaten weiter. Die Anwendung verknüpft ihren BusStop-Handler bei Bedarf mit `Trigger`.
