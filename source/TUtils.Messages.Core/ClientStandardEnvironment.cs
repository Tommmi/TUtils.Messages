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

		public string ClientUri { get; }
		public IBusStop BusStop { get; }
		public IMessageBus Bus { get; }
		public IBusStopFactory BusStopFactory { get; }
     	public IQueueFactory QueueFactory { get; }
		public CancellationToken CancellationToken { get; }
		public CancellationTokenSource CancelSource { get; }
		public IMessageSerializer Serializer { get; }
		public ISystemTimeProvider SystemTime { get; }
		public IUniqueTimeStampCreator UniqueTimeStampCreator { get; }
		public Bridge Bridge { get; }

		public Task<IBusStop> AddNewBusStop(string busStopName)
		{
			return BusStopFactory.Create(busStopName);
		}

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

		// ReSharper disable once UnusedMember.Global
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
		/// 
		/// </summary>
		/// <param name="logWriter"></param>
		/// <param name="clientUri"></param>
		/// <param name="additionalConfiguration">may be null</param>
		/// <param name="diconnectedRetryIntervallTimeMs">
		/// how many milli seconds should the client wait at minimum between two failed polling requests ?
		/// Note ! if a server isn't available the client will retry to connect with this 
		/// intervall time. This value hasn't any effect on the time between two successfully executed requests.
		/// The long polling timeout shouldn't be smaller than requestRetryIntervallTimeMs !
		/// </param>
		/// <param name="rootAssemblies">
		/// assemblies, which contains serializable types.
		/// Referenced assemblies will be included automatically.
		/// If nothing is specified the default is Assembly.GetEntry()
		/// For Unittests use Assembly.GetAssembly(GetType())
		/// </param>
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

		public void Dispose()
		{
			_localBusEnvironment?.Dispose();
		}
	}
}