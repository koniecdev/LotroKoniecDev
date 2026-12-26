using FluentValidation;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.Exporting;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Application.Features.PreflightChecking;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.Application.Features.UpdateChecking;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Application.Parsers;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Application.Extensions;

public static class ApplicationDependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<IQueryHandler<ExportTextsQuery, Result<ExportSummaryResponse>>, ExportTextsQueryHandler>();
        services.AddScoped<IQueryHandler<PreflightCheckQuery, Result<PreflightReportResponse>>, PreflightCheckQueryHandler>();
        services.AddScoped<ICommandHandler<ApplyPatchCommand, Result<PatchSummaryResponse>>, ApplyPatchCommandHandler>();
        services.AddScoped<ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>>, GameLaunchingCommandHandler>();
        services.AddScoped<ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>>, SyncTranslationFileCommandHandler>();
        services.AddScoped<IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>, CheckForAppUpdateQueryHandler>();
        services.AddScoped<ICommandHandler<InstallAppUpdateCommand, Result>, InstallAppUpdateCommandHandler>();
        services.AddScoped<ICommandHandler<SendErrorReportCommand, Result>, SendErrorReportCommandHandler>();
        services.AddScoped<ICommandHandler<SendUsageSessionCommand, Result>, SendUsageSessionCommandHandler>();
        services.AddScoped<IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>>, CheckGameFolderAccessQueryHandler>();
        services.AddScoped<ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>>, GrantGameFolderAccessCommandHandler>();
        services.AddScoped<ICommandHandler<StartLauncherCommand, Result>, StartLauncherCommandHandler>();
        services.AddScoped<ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>>, SettleCleanStartCommandHandler>();
        services.AddScoped<IQueryHandler<FindEnglishRestoreQuery, Result<bool>>, FindEnglishRestoreQueryHandler>();
        services.AddScoped<ICommandHandler<RestoreEnglishCommand, Result>, RestoreEnglishCommandHandler>();

        services.AddSingleton<IValidator<ApplyPatchCommand>, ApplyPatchCommandValidator>();
        services.AddSingleton<IValidator<GameLaunchingCommand>, GameLaunchingCommandValidator>();
        services.AddSingleton<IValidator<SyncTranslationFileCommand>, SyncTranslationFileCommandValidator>();
        services.AddSingleton<IValidator<InstallAppUpdateCommand>, InstallAppUpdateCommandValidator>();
        services.AddSingleton<IValidator<SendErrorReportCommand>, SendErrorReportCommandValidator>();
        services.AddSingleton<IValidator<SendUsageSessionCommand>, SendUsageSessionCommandValidator>();
        services.AddSingleton<IValidator<GrantGameFolderAccessCommand>, GrantGameFolderAccessCommandValidator>();
        services.AddSingleton<IValidator<StartLauncherCommand>, StartLauncherCommandValidator>();
        services.AddSingleton<IValidator<SettleCleanStartCommand>, SettleCleanStartCommandValidator>();
        services.AddSingleton<IValidator<RestoreEnglishCommand>, RestoreEnglishCommandValidator>();

        services.AddSingleton<ReleaseSignatureVerifier>();
        services.AddSingleton<GameFolderGuard>();
        services.AddSingleton<ITranslationParser, TranslationFileParser>();
        services.AddSingleton<IGameUpdateChecker, GameUpdateChecker>();
        services.AddScoped<IPatchingService, PatchingService>();
        services.AddScoped<ITranslationFileEndpointResolver, TranslationFileEndpointResolver>();
        services.AddScoped<IVersionBaselineService, VersionBaselineService>();
        services.AddScoped<ISubFileWipeDetector, SubFileWipeDetector>();
        services.AddScoped<IGameFontService, GameFontService>();
        services.AddScoped<IPatchIfNeededService, PatchIfNeededService>();
        services.AddScoped<IGameLaunchingStrategy, SimplifiedGameLaunchingStrategy>();

        return services;
    }
}
