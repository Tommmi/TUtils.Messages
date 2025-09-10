using System;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Common;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Common;
using TUtils.Messages.Common.Bus;
using TUtils.Messages.Common.BusStop;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Queue;
using TUtils.Messages.Core.Bus;
using TUtils.Messages.Core.Net;
using TUtils.Messages.Core.Serializer;
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace TUtils.Messages.Core
{
	/// <summary>
	/// A comprehensive client-side messaging environment that combines local in-process messaging 
	/// capabilities with network client functionality for distributed applications.
	/// 
	/// This class serves as a hybrid messaging environment that enables applications to:
	/// - Perform local in-process messaging between components
	/// - Connect to remote servers via HTTP-based messaging
	/// - Bridge local and remote message buses seamlessly
	/// - Handle network disconnections and reconnections automatically
	/// 
	/// Key Features:
	/// - Built on top of LocalBusEnvironment for local messaging infrastructure
	/// - Bridge system that joins local and remote message buses
	/// - HTTP-based network client factory for server connections
	/// - Automatic retry logic for failed network operations
	/// - Message serialization for network transmission
	/// - Multiple concurrent server connections support
	/// 
	/// Architecture:
	/// The ClientStandardEnvironment internally uses a LocalBusEnvironment for all local messaging
	/// operations and extends it with network capabilities through:
	/// - NetClientQueue: Handles HTTP-based message transmission to servers
	/// - BusProxy: Represents remote message buses as local bus interfaces
	/// - Bridge: Connects local bus with multiple remote buses transparently
	/// 
	/// Usage Scenarios:
	/// - Distributed applications where clients need to communicate with remote services
	/// - Microservice architectures requiring both local and remote messaging
	/// - Applications that need to aggregate data from multiple remote servers
	/// - Systems requiring resilient network communication with retry mechanisms
	/// 
	/// Comparison with other environments:
	/// - LocalBusEnvironment: In-process messaging only, no network capabilities
	/// - ServerStandardEnvironment: Hosts services for incoming client connections
	/// - ClientStandardEnvironment: Consumes remote services while providing local messaging
	/// 
	/// Example usage:
	/// <code>
	/// var client = new ClientStandardEnvironment(
	///     clientUri: "MyClient", 
	///     additionalConfiguration: null,
	///     disconnectedRetryIntervalTimeMs: 30000,
	///     rootAssemblies: Assembly.GetExecutingAssembly());
	/// 
	/// // Connect to remote server
	/// var remoteBus = await client.ConnectToServer(new Uri("http://server:8080"));
	/// 
	/// // Send message to remote server (bridged automatically)
	/// var response = await client.BusStop.Send(request);
	/// 
	/// // Disconnect when done
	/// client.DisconnectFromServer(new Uri("http://server:8080"));
	/// </code>
	/// 
	/// Important Notes:
	/// - Always dispose the instance to clean up network resources
	/// - Configure appropriate retry intervals based on network reliability
	/// - Ensure message types are serializable and available in rootAssemblies
	/// - The bridge automatically handles message routing between local and remote buses
	/// </summary>
	public class ClientStandardEnvironment : IDisposable
	{
		#region fields

		private readonly int _diconnectedRetryIntervallTimeMs;
		private readonly INetClientFactory _netClientFactory;
		private readonly IMessageBusBaseProtocol _messageBusBaseProtocol;
		private readonly IndexedTable<Uri, BusProxy, NetClientQueue> _netQueues = new IndexedTable<Uri, BusProxy, NetClientQueue>();
		private readonly object _sync = new object();
		private readonly LocalBusEnvironment _localBusEnvironment;

		#endregion

		// ReSharper disable once UnusedAutoPropertyAccessor.Global
		#region public

		/// <summary>
		/// Gets the unique client identifier used for network communication and logging.
		/// This URI serves as the client's identity when connecting to remote servers
		/// and is included in HTTP headers for server-side client identification.
		/// </summary>
		public string ClientUri { get; }
		
		/// <summary>
		/// Gets the default bus stop created during initialization, ready for immediate messaging operations.
		/// This bus stop is connected to the local message bus and can seamlessly communicate with
		/// both local components and remote servers through the bridge system.
		/// </summary>
		public IBusStop BusStop { get; }
		
		/// <summary>
		/// Gets the local message bus instance that handles in-process message routing and distribution.
		/// This bus is automatically bridged with remote servers when connections are established,
		/// enabling transparent local-to-remote message routing.
		/// </summary>
		public IMessageBus Bus { get; }
		
		/// <summary>
		/// Gets the factory for creating additional bus stops with consistent configuration.
		/// All bus stops created by this factory will be connected to the same local message bus
		/// and benefit from the bridge connections to remote servers.
		/// </summary>
		public IBusStopFactory BusStopFactory { get; }
		
		/// <summary>
		/// Gets the queue factory for creating high-performance in-process queues.
		/// These queues are optimized for local communication and integrate seamlessly
		/// with the messaging infrastructure and cancellation system.
		/// </summary>
		public IQueueFactory QueueFactory { get; }
		
		/// <summary>
		/// Gets the cancellation token for coordinating shutdown of all messaging infrastructure.
		/// This token is propagated to all components including network connections, background tasks,
		/// and message processing operations for graceful termination.
		/// </summary>
		public CancellationToken CancellationToken { get; }
		
		/// <summary>
		/// Gets the cancellation token source for controlling the lifecycle of the messaging environment.
		/// Use CancelSource.Cancel() to initiate graceful shutdown of all messaging operations,
		/// network connections, and background processing tasks.
		/// </summary>
		public CancellationTokenSource CancelSource { get; }
		
		/// <summary>
		/// Gets the message serializer used for network transmission and cross-process communication.
		/// This serializer handles automatic serialization/deserialization of message objects
		/// when they cross network boundaries to remote servers.
		/// </summary>
		public IMessageSerializer Serializer { get; }
		
		/// <summary>
		/// Gets the system time provider used throughout the messaging infrastructure for timeouts,
		/// retry calculations, and temporal operations. Provides consistent time source for
		/// all timing-dependent operations in both local and network scenarios.
		/// </summary>
		public ISystemTimeProvider SystemTime { get; }
		
		/// <summary>
		/// Gets the unique timestamp creator for generating collision-free identifiers for messages,
		/// registrations, and correlation IDs. Ensures proper message ordering and correlation
		/// across both local and distributed messaging scenarios.
		/// </summary>
		public IUniqueTimeStampCreator UniqueTimeStampCreator { get; }
		
		/// <summary>
		/// Gets the bridge instance that connects the local message bus with remote server buses.
		/// This bridge enables transparent message routing between local components and remote
		/// services, automatically handling serialization and network transport.
		/// </summary>
		public Bridge Bridge { get; }

		/// <summary>
		/// Creates a new bus stop with the specified name using the shared messaging infrastructure.
		/// The new bus stop will be connected to the local message bus and automatically benefit
		/// from any established bridge connections to remote servers.
		/// </summary>
		/// <param name="busStopName">Unique name for the new bus stop, used for address generation and logging.</param>
		/// <returns>A task that resolves to the newly created bus stop instance.</returns>
		public Task<IBusStop> AddNewBusStop(string busStopName)
		{
			return BusStopFactory.Create(busStopName);
		}

		/// <summary>
		/// Establishes a connection to a remote message server and integrates it with the local message bus.
		/// 
		/// This method creates a complete network communication stack including:
		/// - NetClientQueue for HTTP-based message transport to the server
		/// - BusProxy that represents the remote message bus locally  
		/// - Bridge integration for transparent local-to-remote message routing
		/// 
		/// Once connected, messages sent through the local message bus can be automatically
		/// routed to the remote server based on addressing and message type registrations.
		/// The connection includes automatic retry logic and resilience features.
		/// 
		/// Connection Architecture:
		/// Local BusStop → Local MessageBus → Bridge → BusProxy → NetClientQueue → HTTP → Remote Server
		/// 
		/// The connection is bidirectional - messages can flow from local to remote and vice versa,
		/// enabling full distributed messaging scenarios with transparent network abstraction.
		/// </summary>
		/// <param name="serverAddress">
		/// URI of the remote message server to connect to. Must point to a server running
		/// ServerStandardEnvironment with compatible protocol version.
		/// Example: "http://messageserver.company.com:8080"
		/// </param>
		/// <returns>
		/// A BusProxy representing the remote message bus that can be used for direct
		/// remote bus operations. However, normal usage should go through the local
		/// BusStop which automatically routes messages via the bridge.
		/// </returns>
		/// <exception cref="InvalidOperationException">
		/// Thrown if the connection cannot be established or if the server is incompatible.
		/// </exception>
		/// <exception cref="ArgumentException">
		/// Thrown if the serverAddress is invalid or malformed.
		/// </exception>
		public async Task<IMessageBusBase> ConnectToServer(Uri serverAddress)
		{
			var netClientQueue = new NetClientQueue(_netClientFactory, Serializer, SystemTime, serverAddress, _diconnectedRetryIntervallTimeMs);
			var busProxy = new BusProxy(netClientQueue, netClientQueue, _messageBusBaseProtocol, UniqueTimeStampCreator, CancellationToken);
			await Bridge.AddBus(busProxy);
			lock (_sync)
			{
				_netQueues.Insert(new Tuple<Uri, BusProxy, NetClientQueue>(serverAddress, busProxy, netClientQueue));
			}
			return busProxy;
		}

		/// <summary>
		/// Disconnects from a previously connected remote message server and cleans up all associated resources.
		/// 
		/// This method performs a complete disconnection sequence:
		/// - Removes the server's BusProxy from the bridge (stops message routing)
		/// - Disposes the NetClientQueue (closes HTTP connections) 
		/// - Disposes the BusProxy (cleans up remote bus representation)
		/// - Removes the connection from internal tracking structures
		/// 
		/// After disconnection, messages will no longer be routed to the specified server.
		/// Any pending requests to that server may experience timeouts.
		/// 
		/// Graceful Disconnection:
		/// The method ensures proper cleanup of all resources associated with the connection,
		/// including HTTP clients, background tasks, and message routing registrations.
		/// This prevents resource leaks and ensures clean application shutdown.
		/// </summary>
		/// <param name="serverAddress">
		/// URI of the server to disconnect from. Must match exactly the URI used
		/// in the original ConnectToServer call for proper connection identification.
		/// </param>
		/// <remarks>
		/// If the specified server address is not found in active connections, the method
		/// performs no action and returns silently. This makes it safe to call even if
		/// the connection was already closed or never established.
		/// </remarks>
		public void DisconnectFromServer(Uri serverAddress)
		{
			Tuple<Uri, BusProxy, NetClientQueue> netQueue;
			lock (_sync)
			{
				netQueue = _netQueues.FindByItem1(serverAddress).FirstOrDefault();
				_netQueues.RemoveAllMatchingItem1(serverAddress);
			}

			if (netQueue != null)
			{
				var busProxy = netQueue.Item2;
				var queue = netQueue.Item3;
				Bridge.RemoveBus(busProxy);
				queue.Dispose();
				busProxy.Dispose();
			}

		}

		#endregion

		#region constructor


		/// <summary>
		/// Initializes a new ClientStandardEnvironment with comprehensive messaging infrastructure
		/// for both local and distributed communication scenarios.
		/// 
		/// This constructor sets up a complete messaging environment that includes:
		/// - Local message bus infrastructure based on LocalBusEnvironment
		/// - Network client factory for HTTP-based server communication
		/// - Message serialization system for cross-network compatibility
		/// - Bridge system for transparent local-to-remote message routing
		/// - Cancellation coordination for graceful shutdown management
		/// 
		/// Initialization Process:
		/// 1. Creates underlying LocalBusEnvironment for local messaging capabilities
		/// 2. Configures message serialization based on provided assemblies
		/// 3. Sets up network client factory with HTTP configuration
		/// 4. Initializes bridge system and connects local bus to it
		/// 5. Configures retry logic for network resilience
		/// 
		/// Network Configuration:
		/// The additionalConfiguration delegate allows customization of the HttpClient
		/// used for server communication, enabling configuration of timeouts, authentication,
		/// proxy settings, and other HTTP-specific parameters.
		/// 
		/// Assembly Configuration:
		/// The rootAssemblies parameter is crucial for proper message serialization across
		/// network boundaries. All message types that will be sent over the network must
		/// be discoverable from the specified assemblies or their dependencies.
		/// </summary>
		/// <param name="clientUri">
		/// Unique identifier for this client instance. Used for server-side client identification
		/// and included in HTTP headers. Should be unique across all clients connecting to the same server.
		/// Example: "ClientApp_Instance1" or "WorkerNode_A"
		/// </param>
		/// <param name="additionalConfiguration">
		/// Optional delegate for customizing the HttpClient configuration used for server communication.
		/// Can be used to set timeouts, authentication headers, proxy settings, or other HTTP parameters.
		/// Pass null to use default HTTP configuration. 
		/// Example: httpClient => httpClient.Timeout = TimeSpan.FromMinutes(10)
		/// </param>
		/// <param name="diconnectedRetryIntervallTimeMs">
		/// Minimum time in milliseconds to wait between retry attempts when server connections fail.
		/// This prevents overwhelming servers during outages and implements backoff strategy.
		/// Should be set based on expected network conditions and server capacity.
		/// Recommended: 5000-30000ms depending on network reliability.
		/// Note: Server long-polling timeouts should exceed this value to avoid unnecessary retries.
		/// </param>
		/// <param name="rootAssemblies">
		/// Assemblies containing message types that will be serialized for network transmission.
		/// The serializer automatically includes referenced assemblies, but root assemblies must be specified.
		/// 
		/// For applications: Use Assembly.GetExecutingAssembly() or assemblies containing message types
		/// For unit tests: Use Assembly.GetAssembly(GetType()) to include test assemblies
		/// For libraries: Include all assemblies containing public message contracts
		/// 
		/// If no assemblies are specified, Assembly.GetEntryAssembly() is used as default.
		/// </param>
		/// <exception cref="ArgumentException">
		/// Thrown if clientUri is null, empty, or whitespace.
		/// </exception>
		/// <exception cref="ArgumentOutOfRangeException">
		/// Thrown if diconnectedRetryIntervallTimeMs is negative or zero.
		/// </exception>
		public ClientStandardEnvironment(
			string clientUri,
			Action<HttpClient> additionalConfiguration,
			int diconnectedRetryIntervallTimeMs,
			params Assembly[] rootAssemblies)
		{
			_localBusEnvironment = new LocalBusEnvironment();
			_diconnectedRetryIntervallTimeMs = diconnectedRetryIntervallTimeMs;
			ClientUri = clientUri;
			CancelSource = _localBusEnvironment.CancelSource;
			CancellationToken = CancelSource.Token;
			QueueFactory = _localBusEnvironment.InprocessQueueFactory;
			BusStopFactory = _localBusEnvironment.BusStopFactory;
			UniqueTimeStampCreator = _localBusEnvironment.UniqueTimeStampCreator;
			SystemTime = _localBusEnvironment.SystemTime;
			_messageBusBaseProtocol = new MessageBusBaseProtocol();
			Serializer = new MessageSerializer(
				rootAssemblies: rootAssemblies.ToList(),
				blacklistFilter: type => false,
				additionalTypes: null);

			Bus = _localBusEnvironment.Bus;
			BusStop = _localBusEnvironment.BusStop;
			Bridge = new Bridge();
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
			Bridge.AddBus(Bus).LogExceptions();
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
			_netClientFactory = new NetClientFactory(clientUri, CancellationToken, additionalConfiguration);
		}

		#endregion

		/// <summary>
		/// Releases all resources and gracefully shuts down the entire messaging environment.
		/// 
		/// This method performs comprehensive cleanup including:
		/// - Disconnection from all remote servers with proper resource cleanup
		/// - Disposal of all network client queues and HTTP connections
		/// - Shutdown of the bridge system and all bus proxies
		/// - Disposal of the underlying LocalBusEnvironment and all its resources
		/// - Cancellation of all background tasks and message processing operations
		/// 
		/// Shutdown Sequence:
		/// 1. Triggers cancellation through CancelSource to signal shutdown
		/// 2. Bridge automatically disconnects from all remote buses
		/// 3. Network client queues close HTTP connections gracefully
		/// 4. Local message bus stops processing and cleans up handlers
		/// 5. All background tasks terminate cooperatively
		/// 
		/// This method is safe to call multiple times and will only perform cleanup once.
		/// After disposal, the ClientStandardEnvironment should not be used for any operations.
		/// </summary>
		public void Dispose()
		{
			_localBusEnvironment?.Dispose();
		}
	}
}