using Reelkeeper.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.Cli;

/// <summary>Builds the service provider on first use, so help and usage errors never touch the catalog code.</summary>
public sealed class LazyServices(Func<IServiceProvider> build) : IServiceProvider
{
    readonly Lazy<IServiceProvider> _inner = new(build);
    public object? GetService(Type serviceType) => _inner.Value.GetService(serviceType);
}

/// <summary>The one wiring shared with the App (Reelkeeper.Hosting AddReelkeeper).</summary>
public static class Composition
{
    public static IServiceProvider Build() => ReelkeeperServices.Build(new ReelkeeperOptions { Previews = true });
}
