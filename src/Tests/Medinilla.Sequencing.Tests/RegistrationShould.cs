using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Medinilla.Sequencing.Tests;

public class RegistrationShould
{
    [Fact]
    public void Throw_when_ingress_is_missing()
    {
        var services = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddOcppJSequencing());

        Assert.Contains(nameof(IChargerIngress), exception.Message);
    }

    [Fact]
    public void Throw_when_connections_are_missing()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IChargerIngress>(new FakeChargerIngress());

        var exception = Assert.Throws<InvalidOperationException>(() => services.AddOcppJSequencing());

        Assert.Contains(nameof(IChargerConnections), exception.Message);
    }

    [Fact]
    public async Task Wrap_existing_registrations_and_share_one_sequencer()
    {
        var innerIngress = new FakeChargerIngress();
        var innerConnections = new FakeChargerConnections();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerIngress>(innerIngress);
        services.AddSingleton<IChargerConnections>(innerConnections);

        services.AddOcppJSequencing();

        using var provider = services.BuildServiceProvider();
        var ingress = provider.GetRequiredService<IChargerIngress>();
        var connections = provider.GetRequiredService<IChargerConnections>();
        var sequencer = provider.GetRequiredService<ConnectionSequencer>();

        Assert.IsType<SequencingChargerIngress>(ingress);
        Assert.IsType<SequencingChargerConnections>(connections);
        Assert.NotSame(innerIngress, ingress);
        Assert.NotSame(innerConnections, connections);
        Assert.Same(sequencer, provider.GetRequiredService<ConnectionSequencer>());

        var session = SequencerHarness.Session();
        await ingress.ConnectAsync(session);
        await ingress.FrameAsync(session, TestFrames.Call("in1"));

        Assert.Single(innerIngress.Connects);
        Assert.Equal(
            new[] { TestFrames.CallText("in1") },
            innerIngress.Frames.Select(f => f.Frame).ToArray());

        await connections.SendAsync(session.ChargerId, session.ConnectionId, TestFrames.Call("out1"));
        Assert.Equal(
            new[] { TestFrames.CallText("out1") },
            innerConnections.Sends.Select(s => s.Frame).ToArray());
    }

    [Fact]
    public async Task Wrap_factory_and_type_registrations()
    {
        var innerIngress = new FakeChargerIngress();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerIngress>(_ => innerIngress);
        services.AddSingleton<IChargerConnections, FakeChargerConnections>();

        services.AddOcppJSequencing();

        using var provider = services.BuildServiceProvider();
        var ingress = provider.GetRequiredService<IChargerIngress>();
        var connections = provider.GetRequiredService<IChargerConnections>();

        Assert.IsType<SequencingChargerIngress>(ingress);
        Assert.IsType<SequencingChargerConnections>(connections);

        var session = SequencerHarness.Session();
        await ingress.ConnectAsync(session);
        Assert.Single(innerIngress.Connects);

        Assert.True(await connections.SendAsync(session.ChargerId, session.ConnectionId, TestFrames.Call("out1")));
    }

    [Fact]
    public async Task Create_singleton_type_original_once_across_calls()
    {
        CountingChargerIngress.Created = 0;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerIngress, CountingChargerIngress>();
        services.AddSingleton<IChargerConnections, FakeChargerConnections>();

        services.AddOcppJSequencing();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var ingress = provider.GetRequiredService<IChargerIngress>();
        var session = SequencerHarness.Session();
        await ingress.ConnectAsync(session);
        await ingress.FrameAsync(session, TestFrames.Call("in1"));
        await ingress.DisconnectAsync(session);

        Assert.Equal(1, CountingChargerIngress.Created);
    }

    [Fact]
    public async Task Scope_original_ingress_per_call_without_capturing_scoped_dependencies()
    {
        var tracker = new ScopedIngressTracker();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(tracker);
        services.AddScoped<ScopedDependency>();
        services.AddScoped<IChargerIngress, ScopedChargerIngress>();
        services.AddSingleton<IChargerConnections>(new FakeChargerConnections());

        services.AddOcppJSequencing();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        using var scope = provider.CreateScope();
        var ingress = scope.ServiceProvider.GetRequiredService<IChargerIngress>();

        Assert.IsType<SequencingChargerIngress>(ingress);

        var session = SequencerHarness.Session();
        await ingress.ConnectAsync(session);
        await ingress.FrameAsync(session, TestFrames.Call("in1"));

        Assert.Equal(2, tracker.Ingresses.Count);
        Assert.Equal(2, tracker.Dependencies.Count);
        Assert.NotSame(tracker.Ingresses[0], tracker.Ingresses[1]);
        Assert.NotSame(tracker.Dependencies[0], tracker.Dependencies[1]);
        Assert.Single(tracker.Ingresses[0].Connects);
        Assert.Empty(tracker.Ingresses[0].Frames);
        Assert.Empty(tracker.Ingresses[1].Connects);
        Assert.Equal(
            new[] { TestFrames.CallText("in1") },
            tracker.Ingresses[1].Frames.Select(f => f.Frame).ToArray());
    }

    [Fact]
    public void Register_sweeper_as_hosted_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerIngress>(new FakeChargerIngress());
        services.AddSingleton<IChargerConnections>(new FakeChargerConnections());

        services.AddOcppJSequencing();

        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void Bind_options_from_configuration_and_apply_configure_afterward()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ocpp:Sequencing:InboundQueueLimit"] = "7",
                ["Ocpp:Sequencing:CallTimeout"] = "00:00:30",
                ["Ocpp:Sequencing:SweepInterval"] = "00:00:02",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IChargerIngress>(new FakeChargerIngress());
        services.AddSingleton<IChargerConnections>(new FakeChargerConnections());

        services.AddOcppJSequencing(options =>
        {
            options.InboundQueueLimit = 9;
        });

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<OcppJSequencingOptions>>().Value;

        Assert.Equal(9, options.InboundQueueLimit);
        Assert.Equal(TimeSpan.FromSeconds(30), options.CallTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), options.SweepInterval);
    }

    [Fact]
    public void Use_default_options()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IChargerIngress>(new FakeChargerIngress());
        services.AddSingleton<IChargerConnections>(new FakeChargerConnections());

        services.AddOcppJSequencing();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<OcppJSequencingOptions>>().Value;

        Assert.Equal(3, options.InboundQueueLimit);
        Assert.Equal(TimeSpan.FromSeconds(90), options.CallTimeout);
        Assert.Equal(TimeSpan.FromSeconds(5), options.SweepInterval);
    }

    private sealed class CountingChargerIngress : IChargerIngress
    {
        public static int Created;

        public CountingChargerIngress() => Interlocked.Increment(ref Created);

        public Task ConnectAsync(ChargerSession session, CancellationToken ct = default) => Task.CompletedTask;
        public Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync(ChargerSession session, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ScopedIngressTracker
    {
        public List<ScopedDependency> Dependencies { get; } = new();
        public List<ScopedChargerIngress> Ingresses { get; } = new();
    }

    private sealed class ScopedDependency
    {
        public ScopedDependency(ScopedIngressTracker tracker)
        {
            tracker.Dependencies.Add(this);
        }
    }

    private sealed class ScopedChargerIngress : IChargerIngress
    {
        private readonly ScopedDependency _dependency;
        private readonly List<ChargerSession> _connects = new();
        private readonly List<(ChargerSession Session, string Frame)> _frames = new();

        public ScopedChargerIngress(ScopedDependency dependency, ScopedIngressTracker tracker)
        {
            _dependency = dependency;
            tracker.Ingresses.Add(this);
        }

        public IReadOnlyList<ChargerSession> Connects => _connects;
        public IReadOnlyList<(ChargerSession Session, string Frame)> Frames => _frames;

        public Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
        {
            _connects.Add(session);
            return Task.CompletedTask;
        }

        public Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
        {
            _frames.Add((session, System.Text.Encoding.UTF8.GetString(frame)));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
