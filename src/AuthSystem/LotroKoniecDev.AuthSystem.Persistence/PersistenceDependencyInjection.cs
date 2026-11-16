using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationRoles.Entities;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.AuthSystem.Persistence.Settings;
using LotroKoniecDev.Options;
using LotroKoniecDev.SharedKernel.Constants;
namespace LotroKoniecDev.AuthSystem.Persistence;

public static class PersistenceDependencyInjection
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddAuthPersistence()
        {
            services.AddSingleton<IValidator<ConnectionStringSettings>, ConnectionStringSettingsValidator>();

            // Every save of the auth context passes it, so a writer cannot forget its security event
            // (ADR-0075). It keeps no state.
            services.AddSingleton<IInterceptor, SecurityEventGuardInterceptor>();
            services.AddOptionsWithFluentValidation<ConnectionStringSettings>(ConnectionStringSettings.ConfigurationSection);

            services.AddDbContext<AuthDbContext>((sp, options) =>
            {
                options.UseNpgsql(
                    AuthDatabaseConnectionString.CapOpenTimeout(
                        sp.GetRequiredService<IOptions<ConnectionStringSettings>>().Value.AuthDatabase),
                    npgsqlOptions =>
                    {
                        npgsqlOptions.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(10),
                            errorCodesToAdd: null);
                        npgsqlOptions.CommandTimeout(30);
                        npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", DatabaseSchemas.Auth);
                    });

                options.UseOpenIddict();

                // The interceptors come from DI because the outbox wake-up needs the relay's signal, and
                // that lives in the API project (ADR-0038 §6).
                options.AddInterceptors(sp.GetServices<IInterceptor>());
            });

            services.AddIdentityCore<ApplicationUser>(options =>
                {
                    options.Password.RequireDigit = true;
                    options.Password.RequireLowercase = true;
                    options.Password.RequireUppercase = true;
                    options.Password.RequireNonAlphanumeric = true;
                    options.Password.RequiredLength = PasswordConstants.MinLength;
                    options.User.RequireUniqueEmail = true;
                    options.User.AllowedUserNameCharacters = UsernameConstants.AllowedCharacters;
                    options.SignIn.RequireConfirmedEmail = true;
                    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                    options.Lockout.MaxFailedAccessAttempts = 5;
                })
                // The breach check runs every password validator a second time (ADR-0066, 2026-10-12
                // amendment), so each one must stay cheap and free of side effects.
                .AddPasswordValidator<PasswordMaxLengthValidator>()
                .AddRoles<ApplicationRole>()
                .AddSignInManager()
                .AddDefaultTokenProviders()
                .AddTokenProvider<AccountDeletionCancellationTokenProvider>(
                    AccountDeletionCancellationTokenProvider.ProviderName)
                .AddTokenProvider<EmailChangeTokenProvider>(
                    EmailChangeTokenProvider.ProviderName)
                // AddTokenProvider needs only IUserTwoFactorTokenProvider<TUser>, so the hand-written
                // revert provider registers like the others (ADR-0048).
                .AddTokenProvider<EmailChangeRevertTokenProvider>(
                    EmailChangeRevertTokenProvider.ProviderName)
                .AddEntityFrameworkStores<AuthDbContext>();

            services.AddOptions<EmailChangeTokenProviderOptions>();
            services.AddOptions<EmailChangeRevertTokenProviderOptions>();

            services.Configure<DataProtectionTokenProviderOptions>(options =>
            {
                options.TokenLifespan = TimeSpan.FromHours(24);
            });

            return services;
        }
    }
}
