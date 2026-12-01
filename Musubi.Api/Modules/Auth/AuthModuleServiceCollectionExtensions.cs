using System;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Musubi.Api.Modules.Auth.Data;
using Musubi.Api.Platform.Data;

namespace Musubi.Api.Modules.Auth;

/// <summary>Registro DI del modulo M-01 (Autenticacion y usuarios).</summary>
internal static class AuthModuleServiceCollectionExtensions
{
    /// <summary>Registra los repositorios de identidad (Mongo o en memoria segun <c>UseInMemoryDatabase</c>, lazy) y los servicios de sesion.</summary>
    /// <param name="services">La coleccion de servicios.</param>
    public static void AddAuthModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Los fakes son singletons: en memoria, el estado vive mientras viva el proceso.
        var communities = new InMemoryCommunityRepository();
        var users = new InMemoryUserRepository();
        var codes = new InMemoryVerificationCodeRepository();
        var tokens = new InMemoryRefreshTokenRepository();

        services.AddSingleton<ICommunityRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? communities
            : new MongoCommunityRepository(provider.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IUserRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? users
            : new MongoUserRepository(provider.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IVerificationCodeRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? codes
            : new MongoVerificationCodeRepository(provider.GetRequiredService<IMongoDatabase>()));
        services.AddSingleton<IRefreshTokenRepository>(provider => MongoServiceCollectionExtensions.UseInMemory(provider)
            ? tokens
            : new MongoRefreshTokenRepository(provider.GetRequiredService<IMongoDatabase>()));

        // Servicios de dominio (02-03); los endpoints nacen con HU-01, HU-02 y HU-03.
        services.AddSingleton<PasswordHashing>();
        // HU-42: los indicadores de uso de este modulo para M-14.
        services.AddSingleton<IUserIndicators, UserIndicators>();
        services.AddSingleton<RefreshTokenService>();
        services.AddOptions<LegalOptions>().BindConfiguration(LegalOptions.Section);
        services.AddSingleton<SessionIssuer>();
        services.AddSingleton<VerificationCodeService>();
        services.AddSingleton<RegistrationService>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<TwoStepPolicy>();
        services.AddSingleton<IPasswordConfirmation, PasswordConfirmation>();
        services.AddSingleton<LoginService>();
        services.AddSingleton<TwoStepSettingsService>();
        services.AddSingleton<PasswordRecoveryService>();
        services.AddSingleton<AccountDeletionService>();
        services.AddSingleton<IAccountDataEraser, SessionRevocationEraser>();
        services.AddSingleton<PasswordChangeService>();
        services.AddSingleton<IMemberDirectory, MemberDirectory>();
        services.AddOptions<AdminOptions>().BindConfiguration(AdminOptions.Section);
        services.AddSingleton<IAccountModeration, AccountModeration>();
    }
}
