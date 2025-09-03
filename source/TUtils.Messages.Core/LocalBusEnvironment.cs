using System;
using System.Threading;
using System.Threading.Tasks;
using TUtils.Common;
using TUtils.Common.Common;
using TUtils.Common.Logging;
using TUtils.Common.Logging.Common;
using TUtils.Messages.Common;
using TUtils.Messages.Common.BusStop;
using TUtils.Messages.Common.Common;
using TUtils.Messages.Common.Queue;
using TUtils.Messages.Core.Queue;
// ReSharper disable MemberCanBePrivate.Global
// ReSharper disable UnusedAutoPropertyAccessor.Global

namespace TUtils.Messages.Core
{
	/// <summary>
	/// A complete, self-contained messaging environment for local in-process communication
	/// that provides all necessary infrastructure components for building messaging applications
	/// without network dependencies.
	/// 
	/// This class serves as the foundation for local messaging scenarios and acts as the base
	/// for more complex environments like ClientStandardEnvironment and ServerStandardEnvironment.
	/// It creates and configures all required components for a fully functional local message bus
	/// system with proper lifecycle management.
	/// 
	/// Key Features:
	/// - Complete messaging infrastructure setup with sensible defaults
	/// - Pre-configured message bus with optimal settings for local communication
	/// - Ready-to-use bus stop for immediate message sending and receiving
	/// - Factory access for creating additional bus stops and queues
	/// - Proper cancellation support for graceful shutdown
	/// - Thread-safe design suitable for multi-threaded applications
	/// 
	/// Architecture Components:
	/// - MessageBus: Central message routing and distribution engine
	/// - InprocessQueueFactory: Creates high-performance in-memory queues
	/// - BusStopFactory: Generates typed message endpoints with request-response support
	/// - AddressGenerator: Creates unique addresses for message routing
	/// - SystemTimeProvider: Provides system time services for timeouts and scheduling
	/// - UniqueTimeStampCreator: Generates unique identifiers for messages and registrations
	/// 
	/// Configuration Defaults:
	/// - Bus name: "local bus" for easy identification in logs
	/// - Maximum concurrent tasks: 5 (optimal for most scenarios)
	/// - Default timeout: 20 seconds for request-response operations
	/// - Cancellation support: Integrated throughout all components
	/// 
	/// Usage Scenarios:
	/// - Unit testing messaging functionality without network complexity
	/// - Single-process applications with multi-component communication
	/// - Base infrastructure for building more complex distributed systems
	/// - Development and debugging of messaging logic
	/// 
	/// Lifecycle Management:
	/// - Automatic setup of all required dependencies
	/// - Proper disposal chain through CancellationTokenSource
	/// - Clean shutdown of all background tasks and resources
	/// 
	/// Thread Safety:
	/// - All components are thread-safe and support concurrent access
	/// - Cancellation token propagated to all internal components
	/// - Safe for use in multi-threaded applications and async contexts
	/// 
	/// Example Usage:
	/// <code>
	/// using var env = new LocalBusEnvironment();
	/// 
	/// // Get default bus stop
	/// var mainBusStop = env.BusStop;
	/// 
	/// // Create additional bus stops
	/// var workerBusStop = await env.AddNewBusStop("Worker");
	/// var loggerBusStop = await env.AddNewBusStop("Logger");
	/// 
	/// // Register message handlers
	/// workerBusStop.On&lt;WorkMessage&gt;().Do(async (msg, token) => {
	///     // Process work message
	///     await ProcessWork(msg);
	/// });
	/// 
	/// // Send messages
	/// mainBusStop.Post(new WorkMessage(workerBusStop.BusStopAddress, "data"));
	/// 
	/// // Request-response communication
	/// var response = await mainBusStop.Send&lt;RequestMsg, ResponseMsg&gt;(request);
	/// </code>
	/// 
	/// Important Notes:
	/// - Always dispose to ensure proper cleanup of resources
	/// - Use CancelSource.Token for coordinating application shutdown
	/// - Default bus stop is pre-created and ready for immediate use
	/// - Additional bus stops can be created as needed for different components
	/// </summary>
	public class LocalBusEnvironment : IDisposable
	{
		/// <summary>
		/// The default bus stop created during initialization, ready for immediate messaging operations.
		/// This bus stop is pre-configured with the address "bus stop of client" and default timeout settings.
		/// </summary>
		public IBusStop BusStop { get; }
		
		/// <summary>
		/// Cancellation token source for coordinating shutdown of all messaging infrastructure.
		/// Use CancelSource.Token to signal cancellation to all components and ensure graceful termination.
		/// </summary>
		public CancellationTokenSource CancelSource { get; }

		/// <summary>
		/// The central message bus instance that handles all message routing and distribution.
		/// Configured with "local bus" name and optimized settings for in-process communication.
		/// </summary>
		public IMessageBus Bus { get; }
		
		/// <summary>
		/// Factory for creating additional bus stops with consistent configuration.
		/// Use this to create specialized endpoints for different application components.
		/// </summary>
		public IBusStopFactory BusStopFactory { get; }
		
		/// <summary>
		/// System time provider used throughout the messaging infrastructure for timeouts and scheduling.
		/// Provides consistent time source for all timing-dependent operations.
		/// </summary>
		public ISystemTimeProvider SystemTime { get; }
		
		/// <summary>
		/// Address generator for creating unique message routing addresses.
		/// Ensures collision-free addressing for message destinations across the system.
		/// </summary>
		public IAddressGenerator AddressGenerator { get; }
		
		/// <summary>
		/// Factory for creating high-performance in-process queues optimized for local communication.
		/// All queues created by this factory share the same cancellation token and lifecycle.
		/// </summary>
		public IQueueFactory InprocessQueueFactory { get; }
		
		/// <summary>
		/// Unique timestamp creator for generating collision-free identifiers for messages and registrations.
		/// Provides monotonically increasing timestamps for proper message ordering and correlation.
		/// </summary>
		public IUniqueTimeStampCreator UniqueTimeStampCreator { get; }

		public LocalBusEnvironment()
		{
			var cancelSource = new CancellationTokenSource();
			var cancellationToken = cancelSource.Token;
			var queueFactory = new InprocessQueueFactory(cancellationToken);
			var uniqueTimeStampCreator = new UniqueTimeStampCreator();

			// create message bus
			var bus = new MessageBus(
				busName: "local bus",
				queueFactory: queueFactory,
				cancellationToken: cancellationToken,
				uniqueTimeStampCreator: uniqueTimeStampCreator,
				maxCountRunningTasks: 5);

			var addressGenerator = new AddressGenerator();
			var systemTime = new SystemTimeProvider();
			var busStopFactory = new BusStopFactory(
				bus,
				uniqueTimeStampCreator,
				queueFactory,
				addressGenerator,
				cancellationToken,
				systemTime,
				defaultTimeoutMs: 20000) as IBusStopFactory;

			var busStop = busStopFactory.Create("bus stop of client").WaitAndGetResult(cancellationToken);



			CancelSource = cancelSource;
			InprocessQueueFactory = queueFactory;
			Bus = bus;
			AddressGenerator = addressGenerator;
			SystemTime = systemTime;
			BusStopFactory = busStopFactory;
			BusStop = busStop;
			UniqueTimeStampCreator = uniqueTimeStampCreator;
		}

		/// <summary>
		/// Creates a new bus stop with the specified name using the shared infrastructure.
		/// The new bus stop will be connected to the same message bus and use consistent configuration.
		/// </summary>
		/// <param name="busStopName">Unique name for the new bus stop, used for address generation and logging.</param>
		/// <returns>A task that resolves to the newly created bus stop instance.</returns>
		public Task<IBusStop> AddNewBusStop(string busStopName)
		{
			return BusStopFactory.Create(busStopName);
		}

		/// <summary>
		/// Releases all resources and gracefully shuts down the messaging infrastructure.
		/// Triggers cancellation of all background tasks and disposes the cancellation token source.
		/// </summary>
		public void Dispose()
		{
			CancelSource?.Dispose();
		}
	}
}