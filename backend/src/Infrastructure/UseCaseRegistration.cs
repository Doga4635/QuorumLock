using Application.Common;
using Application.EventPools;
using Application.Reservations;
using Application.Users;
using Domain.Entities;
using Infrastructure.Background;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure;

public static class UseCaseRegistration
{
    public static IServiceCollection AddQuorumLockUseCases(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QuorumLock");
        services.AddDbContextFactory<AppDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IUseCaseSessionFactory, UseCaseSessionFactory>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<IApiQueries, ApiQueries>();
        services.AddScoped<IUserCredentials, UserCredentials>();
        services.AddScoped<IUserRegistrationStore, UserCredentials>();
        services.AddScoped<IUserRegistrationService, UserRegistrationService>();
        services.AddScoped<IWebhookAdministration>(provider =>
            new WebhookAdministration(provider.GetRequiredService<AppDbContext>(), configuration["Webhooks:TargetUrl"]));
        services.AddScoped<WebhookAdministrationService>();
        services.AddScoped<IWebhookDispatcher, DatabaseWebhookDispatcher>();
        services.AddScoped<ReservationService>();
        services.AddScoped<EventPoolService>();
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddHttpClient(nameof(WebhookDispatcher), client => client.Timeout = TimeSpan.FromSeconds(10))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
            services.AddHostedService<ExpirationWorker>();
            services.AddHostedService<WebhookDispatcher>();
        }
        return services;
    }

    private sealed class UseCaseSessionFactory(IDbContextFactory<AppDbContext> factory) : IUseCaseSessionFactory
    {
        public async Task<IUseCaseSession> OpenAsync(CancellationToken cancellationToken) =>
            await factory.CreateDbContextAsync(cancellationToken);
    }

    private sealed class SystemClock : IClock
    {
        public DateTimeOffset UtcNow => TimeProvider.System.GetUtcNow();
    }

    private sealed class DatabaseWebhookDispatcher(IWebhookAdministration administration) : IWebhookDispatcher
    {
        public async Task EnqueueAsync(IUseCaseSession session, string eventType, string payload,
            DateTimeOffset occurredAt, CancellationToken cancellationToken)
        {
            var settings = await administration.GetSettingsAsync(cancellationToken);
            var targetUrl = settings.TargetUrl;
            if (!string.IsNullOrWhiteSpace(targetUrl))
                session.Add(new WebhookDelivery(eventType, targetUrl, payload, occurredAt));
        }
    }
}
