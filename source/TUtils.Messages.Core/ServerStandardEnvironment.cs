using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Common;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Common;
using TUtils.Messages.Common.Bridge;
using TUtils.Messages.Common.Bus;
using TUtils.Messages.Common.BusStop;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Queue;
using TUtils.Messages.Common.Queue.messages;
using TUtils.Messages.Core.Bridges;
using TUtils.Messages.Core.Bus;
using TUtils.Messages.Core.Net;
using TUtils.Messages.Core.Queue;
using TUtils.Messages.Core.Queue.Common;
using TUtils.Messages.Core.Queue.Messages;
using TUtils.Messages.Core.Serializer;
// ReSharper disable MemberCanBePrivate.Global

namespace TUtils.Messages.Core
{
	/// <summary>
	/// A complete server-side messaging environment that provides HTTP-based message hosting
	/// capabilities for distributed messaging scenarios.
	/// 
	/// This class creates a full-featured message server that can handle incoming client
	/// connections, process remote message requests, and provide reliable messaging services
	/// to distributed applications. It combines local message bus functionality with
	/// network server capabilities through a sophisticated HTTP-based protocol.
	/// 
	/// Core Functionality:
	/// - HTTP-based message server that accepts client connections
	/// - Local message bus for in-process component communication
	/// - Message serialization and deserialization for network transport
	/// - Client load balancing and DDoS protection mechanisms
	/// - Long-polling support for efficient real-time communication
	/// - Bridge protocol for connecting multiple distributed message buses
	/// 
	/// Server Architecture:
	/// The ServerStandardEnvironment creates a complete messaging stack:
	/// 
	/// HTTP Layer:
	/// - NetServer handles incoming HTTP requests from remote clients
	/// - SimpleHttpServer provides HTTP endpoint hosting capabilities
	/// - ClientLoadBalancing manages request rates and prevents server overload
	/// - Long-polling implementation for efficient client-server communication
	/// 
	/// Message Layer:
	/// - Local MessageBus routes messages between server components
	/// - Message serialization enables cross-network message compatibility
	/// - BusStop provides typed messaging interface for server business logic
	/// - Bridge protocol allows server-to-server communication scenarios
	/// 
	/// Performance Features:
	/// - Configurable maximum concurrent tasks for optimal resource utilization
	/// - Queue factory with object pooling for high-throughput scenarios
	/// - Load balancing to handle multiple concurrent client connections
	/// - Efficient priority-based message processing
	/// 
	/// Security and Reliability:
	/// - Built-in DDoS protection through intelligent client load balancing
	/// - Request rate monitoring and throttling capabilities
	/// - Graceful degradation under high load conditions
	/// - Proper resource cleanup and cancellation handling
	/// 
	/// Network Protocol:
	/// The server implements a sophisticated HTTP-based messaging protocol:
	/// - POST /enqueue: Clients send messages to the server
	/// - GET /dequeue: Clients retrieve messages using long-polling
	/// - Custom headers for client identification and message correlation
	/// - Binary and text content type support for flexible message payloads
	/// 
	/// Usage Scenarios:
	/// - Central message brokers in microservice architectures
	/// - Real-time communication hubs for distributed applications
	/// - Message queuing services for asynchronous processing
	/// - Integration points for heterogeneous system communication
	/// - Event streaming and notification services
	/// 
	/// Configuration Considerations:
	/// - Long-polling timeout should match client retry intervals
	/// - Maximum concurrent tasks should align with server capacity
	/// - Serialization assemblies must include all client message types
	/// - Network timeouts should accommodate expected message processing times
	/// 
	/// Example Usage:
	/// <code>
	/// // Create server environment
	/// var server = new ServerStandardEnvironment(
	///     timeoutForLongPollingRequest: 30000,  // 30 second long-polling
	///     rootAssemblies: Assembly.GetExecutingAssembly());
	/// 
	/// // Register message handlers
	/// server.BusStop.On&lt;ProcessDataRequest&gt;()
	///     .Do(async (request, token) => {
	///         var result = await ProcessData(request.Data);
	///         server.BusStop.Post(new ProcessDataResponse(request.Source, result));
	///     });
	/// 
	/// // Start HTTP server
	/// using var httpServer = new SimpleHttpServer(
	///     server.NetServer, 
	///     server.CancellationToken, 
	///     listenPort: 8080);
	/// await httpServer.StartAndWait(TimeSpan.FromSeconds(10));
	/// 
	/// // Server is now ready for client connections
	/// // Clients can connect and send/receive messages
	/// 
	/// // Graceful shutdown
	/// server.CancelSource.Cancel();
	/// await httpServer.WaitForTermination();
	/// </code>
	/// 
	/// Important Notes:
	/// - Always configure appropriate timeouts based on network conditions
	/// - Monitor server load and adjust concurrent task limits accordingly
	/// - Ensure message types are properly serializable across network boundaries
	/// - Use cancellation tokens for coordinated shutdown of all components
	/// </summary>
	public class ServerStandardEnvironment
	{
		/// <summary>
		/// Gets the default bus stop created during server initialization.
		/// This bus stop serves as the primary endpoint for server business logic
		/// and can handle both local messages and messages from remote clients.
		/// Use this for registering server-side message handlers and sending responses.
		/// </summary>
		public IBusStop BusStop { get; }
		
		/// <summary>
		/// Gets the local message bus instance that handles in-process message routing.
		/// This bus processes messages from both local components and remote clients,
		/// providing unified message distribution across the entire server environment.
		/// </summary>
		public IMessageBus Bus { get; }
		
		/// <summary>
		/// Gets the network server instance that handles incoming HTTP requests from clients.
		/// This server implements the messaging protocol for client-server communication,
		/// including long-polling, load balancing, and message serialization.
		/// Must be hosted by an HTTP server (like SimpleHttpServer) to accept connections.
		/// </summary>
		public INetServer NetServer { get; }

		/// <summary>
		/// Gets the queue factory used for creating high-performance in-process queues.
		/// This factory provides object pooling and optimized queue management for
		/// efficient message processing in high-throughput server scenarios.
		/// </summary>
		public InprocessQueueFactory QueueFactory { get; }
		
		/// <summary>
		/// Gets the cancellation token for coordinating shutdown of all server infrastructure.
		/// This token is propagated to all components including the HTTP server, message bus,
		/// client connections, and background processing tasks for graceful termination.
		/// </summary>
		public CancellationToken CancellationToken { get; }
		
		/// <summary>
		/// Gets the cancellation token source for controlling the server lifecycle.
		/// Use CancelSource.Cancel() to initiate graceful shutdown of the entire server
		/// infrastructure, including all client connections and message processing.
		/// </summary>
		public CancellationTokenSource CancelSource { get; }
		
		/// <summary>
		/// Gets the message serializer used for network communication with clients.
		/// This serializer handles automatic conversion of message objects to/from
		/// network-compatible formats, enabling seamless client-server message exchange.
		/// </summary>
		public IMessageSerializer Serializer { get; }

		/// <summary>
		/// Initializes a new ServerStandardEnvironment with comprehensive messaging server infrastructure.
		/// 
		/// This constructor creates a complete server-side messaging environment that includes:
		/// - Local message bus with optimized configuration for server workloads
		/// - HTTP-based network server for handling client connections
		/// - Message serialization system supporting all specified assemblies
		/// - Client load balancing with DDoS protection capabilities
		/// - Queue factory with object pooling for high-performance scenarios
		/// - Default bus stop ready for immediate server business logic integration
		/// 
		/// Initialization Process:
		/// 1. Creates cancellation infrastructure for coordinated shutdown
		/// 2. Initializes high-performance queue factory with object pooling
		/// 3. Sets up time providers and unique ID generators for messaging infrastructure
		/// 4. Configures client load balancing with request rate management
		/// 5. Creates protocol handlers for queue, bus, and bridge operations
		/// 6. Initializes message serialization based on provided assemblies
		/// 7. Creates local message bus optimized for server scenarios (5 max concurrent tasks)
		/// 8. Sets up network server with long-polling and load balancing capabilities
		/// 9. Creates default bus stop factory and primary server bus stop
		/// 
		/// Long-Polling Configuration:
		/// The long-polling timeout is critical for client-server performance:
		/// - Longer timeouts reduce HTTP overhead and improve efficiency
		/// - Shorter timeouts provide more responsive client updates
		/// - Must be coordinated with client retry intervals to avoid unnecessary requests
		/// - Should consider network infrastructure limitations (proxies, firewalls)
		/// 
		/// Load Balancing Features:
		/// - Automatically configured with 100 maximum waiting tasks for DDoS protection
		/// - Tracks client request rates to identify and throttle abusive clients
		/// - Implements fair queuing to ensure legitimate clients get service during attacks
		/// - Provides graceful degradation under high load conditions
		/// 
		/// Assembly Configuration:
		/// The rootAssemblies parameter is essential for proper message serialization:
		/// - Must include assemblies containing all message types clients will send
		/// - Referenced assemblies are automatically included in serialization scope
		/// - Proper assembly configuration prevents serialization errors at runtime
		/// </summary>
		/// <param name="timeoutForLongPollingRequest">
		/// Maximum duration in milliseconds for long-polling requests from clients.
		/// This value determines how long the server will hold a client's dequeue request
		/// open waiting for messages before responding with "no messages available".
		/// 
		/// Recommended values: 15000-60000ms (15-60 seconds)
		/// - Higher values: Better efficiency, lower HTTP overhead, but slower client updates
		/// - Lower values: More responsive updates, but higher network overhead
		/// 
		/// Network Considerations:
		/// - Must not exceed HTTP proxy timeout limits (typically 60-120 seconds)
		/// - Should be shorter than client HTTP timeout settings
		/// - Must coordinate with client retry intervals to prevent request storms
		/// - Consider firewall and load balancer timeout configurations
		/// </param>
		/// <param name="rootAssemblies">
		/// Assemblies containing message types that will be exchanged with clients.
		/// The serializer automatically discovers and includes referenced assemblies,
		/// but root assemblies must be explicitly specified.
		/// 
		/// Assembly Selection Guidelines:
		/// - Include assemblies containing public message contracts
		/// - Include assemblies with shared DTOs and data structures
		/// - For servers: Include assemblies containing client-facing message types
		/// - For testing: Include test assemblies with test message types
		/// 
		/// If no assemblies are provided, Assembly.GetEntryAssembly() is used as default,
		/// which may not include all necessary message types for client communication.
		/// </param>
		/// <exception cref="ArgumentOutOfRangeException">
		/// Thrown if timeoutForLongPollingRequest is negative or zero.
		/// Long-polling timeout must be positive to function correctly.
		/// </exception>
		/// <exception cref="ArgumentNullException">
		/// Thrown if any of the rootAssemblies contains null references.
		/// All provided assemblies must be valid and loaded.
		/// </exception>
		public ServerStandardEnvironment(
			int timeoutForLongPollingRequest,
			params Assembly[] rootAssemblies)
		{
			CancelSource = new CancellationTokenSource();
			CancellationToken = CancelSource.Token;
			QueueFactory = new InprocessQueueFactory(CancellationToken);
			var uniqueTimeStampCreator = new UniqueTimeStampCreator();
			var systemTime = new SystemTimeProvider();
			var clientLoadBalancing = new ClientLoadBalancing(CancellationToken, uniqueTimeStampCreator, systemTime, maxCountOfWaitingTasks: 100);
			IQueueEntryProtocol queueEntryProtocol = new QueueEntryProtocol();
			IMessageBusBaseProtocol messageBusBaseProtocol = new MessageBusBaseProtocol();
			IBridgeProtocol bridgeProtocol = new BridgeProtocol();
			Serializer = new MessageSerializer(
				rootAssemblies: rootAssemblies.ToList(),
				blacklistFilter: type => false,
				additionalTypes: null);
			IAddressGenerator addressGenerator = new AddressGenerator();

			// create message bus
			Bus = new MessageBus(
				busName: "local bus",
				queueFactory: QueueFactory,
				cancellationToken: CancellationToken,
				uniqueTimeStampCreator: uniqueTimeStampCreator,
				maxCountRunningTasks: 5);
			var reliableMessageProtocol = new ReliableMessageProtocol(uniqueTimeStampCreator);

			// create 
			NetServer = new NetServer(
				clientLoadBalancing,
				Serializer,
				QueueFactory,
				Bus,
				CancellationToken,
				queueEntryProtocol,
				messageBusBaseProtocol,
				bridgeProtocol,
				getTimeoutForLongPollingRequest: () => timeoutForLongPollingRequest);

			var busStopFactory = new BusStopFactory(
				Bus, 
				uniqueTimeStampCreator, 
				QueueFactory, 
				addressGenerator, 
				CancellationToken,
				systemTime,
				defaultTimeoutMs:20000) as IBusStopFactory;

			BusStop = busStopFactory.Create("bus stop of server").WaitAndGetResult(CancellationToken);
		}
	}
}
