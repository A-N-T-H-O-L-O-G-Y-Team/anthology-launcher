namespace Anthology.Launcher;

public static class LinuxHostServices
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<LauncherSettingsStore>();
        services.AddSingleton<OfflineTranslationService>();
        services.AddSingleton<CommunityClient>();
        services.AddSingleton<RelayChatClient>();
        services.AddSingleton<SaveProvenanceService>();
        services.AddSingleton<LauncherBridge>();
        services.AddSingleton<Mo2IntegrationService>();
        services.AddSingleton<AnomalyConfigurationService>();
        services.AddSingleton<AnomalySaveCatalogService>();
        services.AddSingleton<BugReportDiagnosticBundleService>();
        services.AddScoped(_ => new Anthology.SupportMail.SupportMailbox(developer: false));
        services.AddSingleton<LauncherOperationGate>();
        services.AddSingleton<LauncherReleaseHistoryStore>();
        services.AddSingleton<LauncherUpdateService>();
        services.AddSingleton<BundledInstallerService>();
        services.AddSingleton<SetupLauncherService>();
    }
}
