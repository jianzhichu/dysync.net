using dy.net.extension;
using dy.net.service;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace dy.net.tests.Unit;

public class ServiceRegistrationTests
{
    [Fact]
    public void ServiceScanExcludesNestedModelsAndPreservesExplicitRegistration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ImageUpdateService>();
        services.AddServicesFromNamespace("dy.net.service", typeof(ImageUpdateService).Assembly);

        Assert.DoesNotContain(services, descriptor => descriptor.ImplementationType?.IsNested == true);
        var imageService = Assert.Single(services, d => d.ServiceType == typeof(ImageUpdateService));
        Assert.Equal(ServiceLifetime.Singleton, imageService.Lifetime);
        Assert.Contains(services, d => d.ImplementationType != typeof(ImageUpdateService)
            && d.ImplementationType?.Namespace == "dy.net.service");

        // Validate the scanned ImageUpdateService registrations exactly as Debug startup does.
        IServiceCollection imageServices = new ServiceCollection();
        foreach (var descriptor in services.Where(d => d.ImplementationType == typeof(ImageUpdateService)
            || d.ImplementationType?.DeclaringType == typeof(ImageUpdateService)))
            imageServices.Add(descriptor);
        imageServices.AddHttpClient();
        imageServices.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = imageServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        Assert.NotNull(provider.GetRequiredService<ImageUpdateService>());
    }
}