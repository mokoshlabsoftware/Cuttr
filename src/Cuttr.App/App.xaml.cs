using System.IO;
using System.Reflection;
using System.Windows;
using System.Runtime.InteropServices;

namespace Cuttr.App;

public partial class App : Application
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    public static string Root { get; } = FindRoot();
    public static string BuildRoot { get; } = FindBuildRoot();
    public static string Artifacts { get; } = Path.Combine(BuildRoot, "artifacts");
    public static bool IsTestRun { get; private set; }
    internal static string LegacyExample(string name)
    {
        var directory=Environment.GetEnvironmentVariable("CUTTR_LEGACY_EXAMPLE_DIR")??Path.Combine(Artifacts,"legacy-example");
        var path=Path.Combine(directory,name);
        if(!File.Exists(path))throw new FileNotFoundException("Set CUTTR_LEGACY_EXAMPLE_DIR to the archived example fixture folder.",path);
        return path;
    }
    internal static int UiErrorCount { get; private set; }
    public static void LogException(Exception error,string operation)
    {
        AppLog.Write("Error",$"{operation}\n{error}");
        try
        {
            var directory=Artifacts;Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory,IsTestRun?"test-errors.log":"app-errors.log"),$"[{DateTimeOffset.Now:O}] {operation}\n{error}\n");
        }
        catch(Exception failure) when(failure is IOException or UnauthorizedAccessException)
        { AppLog.Write("Log",$"Could not write legacy error log: {failure.Message}"); }
    }
    static string FindRoot()
    {
        var configured = Environment.GetEnvironmentVariable("CUTTR_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configured) && IsRepository(configured)) return Path.GetFullPath(configured);
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (IsRepository(dir.FullName)) return dir.FullName;
        // Build output is a sibling of the repository: C:\Projects\cuttr\build.
        // Find the repository without walking into it from the output folder.
        if (FindBuildLocation() is { } build && Directory.GetParent(build) is { } parent)
            foreach (var candidate in parent.EnumerateDirectories())
                if (IsRepository(candidate.FullName)) return candidate.FullName;
        var recorded = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "CuttrRepositoryRoot")?.Value;
        if (!string.IsNullOrWhiteSpace(recorded) && IsRepository(recorded)) return Path.GetFullPath(recorded);
        return Environment.CurrentDirectory;
    }

    static bool IsRepository(string path) => File.Exists(Path.Combine(path, "backend", "worker.py"));

    static string FindBuildRoot() => FindBuildLocation()
        ?? Path.GetFullPath(Path.Combine(Root, "..", "build"));

    static string? FindBuildLocation()
    {
        var configured = Environment.GetEnvironmentVariable("CUTTR_BUILD_DIR");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.Name.Equals("build", StringComparison.OrdinalIgnoreCase)) return dir.FullName;
        return null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    private static void ApplyWindowRendering(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        var window = (Window)sender;
        // Set inheritable local values on every native root, including derived dialogs.
        System.Windows.Media.TextOptions.SetTextFormattingMode(window, System.Windows.Media.TextFormattingMode.Ideal);
        System.Windows.Media.TextOptions.SetTextRenderingMode(window, System.Windows.Media.TextRenderingMode.ClearType);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int cornerPreference = 33; // DWMWA_WINDOW_CORNER_PREFERENCE
        int doNotRound = 1;
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle,
            cornerPreference, ref doNotRound, sizeof(int));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(ApplyWindowRendering));
        AppLog.Write("App",$"Cuttr starting. Root: {Root}; runtime: {Environment.Version}; PID: {Environment.ProcessId}");
        Exit+=(_,args)=>AppLog.Write("App",$"Cuttr stopped. Exit code: {args.ApplicationExitCode}");
        IsTestRun = e.Args.Any(arg => arg is "--gpu-memory-test" or "--calculation-test" or "--file-menu-test" or "--terminal-test" or "--regions-test" or "--preferences-test" or "--self-test" or "--review-test" or "--audit-test" or "--node-actions-test" or "--layer-prompts-test" or "--layers-test" or "--layer-order-test" or "--layer-merge-test" or "--window-test" or "--collections-test" or "--outline-test" or "--islands-test" or "--node-preview-test" or "--license-test");
        SetCurrentProcessExplicitAppUserModelID("Cuttr.CharacterStudio");
        IsTestRun |= e.Args.Contains("--region-editor-test");
        IsTestRun |= e.Args.Contains("--ui-performance-test");
        IsTestRun |= e.Args.Contains("--zoom-performance-test");
        IsTestRun |= e.Args.Contains("--output-progress-test");
        IsTestRun |= e.Args.Contains("--cleanup-test");
        IsTestRun |= e.Args.Contains("--shared-space-test");
        bool layerWorkspaceTest=e.Args.Contains("--layer-workspace-test");
        IsTestRun |= layerWorkspaceTest;
        EditorConnection? connection=null;
        if(!IsTestRun)
        {
            connection=new EditorConnection();
            if(!connection.Claim())
            {
                try { EditorConnection.Forward(e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray()); }
                catch(Exception error) { LogException(error,"Contacting the open editor");MessageBox.Show(error.Message,"Cuttr"); }
                connection.Dispose();
                Shutdown();
                return;
            }
            Exit+=(_,_)=>connection.Dispose();
        }
        Preferences.Load(); CommonSettings.Load();
        Appearance.Initialize();
        L.ChangeLanguage(Preferences.Current.Language);
        DispatcherUnhandledException += (_, args) =>
        {
            LogException(args.Exception,"Unhandled UI error");
            UiErrorCount++;
            if (IsTestRun) { args.Handled = true; return; }
            MessageBox.Show(args.Exception.Message, "Cuttr", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        Directory.CreateDirectory(Artifacts);
        if (!IsTestRun)
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            LicenseDocument license;
            try { license=LicenseDocuments.LoadSamLicense(); }
            catch(Exception error)
            {
                LogException(error,"Loading SAM 3 license");
                MessageBox.Show(L.Get("B3FNKx"),"Cuttr",MessageBoxButton.OK,MessageBoxImage.Error);
                Shutdown(2);return;
            }
            if(!LicenseAcceptance.HasAccepted(license))
            {
                var agreement=new LicenseAcceptanceWindow(license);
                if(agreement.ShowDialog()!=true){Shutdown(0);return;}
                try { LicenseAcceptance.Record(license); }
                catch(Exception error)
                {
                    LogException(error,"Recording SAM 3 license acceptance");
                    MessageBox.Show(L.Get("D8GXL6"),"Cuttr",MessageBoxButton.OK,MessageBoxImage.Error);
                    Shutdown(3);return;
                }
            }
        }
        // Existing desktop scenarios use the legacy fixture workflow.
        var shell = new EditorWindow(legacyLayerTest:IsTestRun && !layerWorkspaceTest);
        var window = shell.Active!;
        MainWindow = shell;
        ShutdownMode=ShutdownMode.OnMainWindowClose;
        if (layerWorkspaceTest) window.Loaded += async (_, _) => await window.RunLayerWorkspaceTest();
        else if (e.Args.Contains("--shared-space-test")) window.Loaded += async (_, _) => await window.RunSharedSpaceTest();
        else if (e.Args.Contains("--cleanup-test")) window.Loaded += async (_, _) => await window.RunCleanupTest();
        else if (e.Args.Contains("--output-progress-test")) window.Loaded += async (_, _) => await window.RunOutputProgressTest();
        else if (e.Args.Contains("--zoom-performance-test")) window.Loaded += async (_, _) => await window.RunZoomPerformanceTest();
        else if (e.Args.Contains("--ui-performance-test")) window.Loaded += async (_, _) => await window.RunPerformanceTest();
        else if (e.Args.Contains("--gpu-memory-test")) window.Loaded += async (_, _) => await window.RunGpuMemoryTest();
        else if (e.Args.Contains("--calculation-test")) window.Loaded += async (_, _) => await window.RunCalculationTest();
        else if (e.Args.Contains("--file-menu-test")) window.Loaded += async (_, _) => await window.RunFileMenuTest();
        else if (e.Args.Contains("--terminal-test")) window.Loaded += async (_, _) => await window.RunTerminalTest();
        else if (e.Args.Contains("--regions-test")) window.Loaded += async (_, _) => await window.RunRegionsTest();
        else if (e.Args.Contains("--preferences-test")) window.Loaded += async (_, _) => await window.RunPreferencesTest();
        else if (e.Args.Contains("--self-test")) window.Loaded += async (_, _) => await window.RunSelfTest();
        else if (e.Args.Contains("--review-test")) window.Loaded += async (_, _) => await window.RunReviewTest();
        else if (e.Args.Contains("--audit-test")) window.Loaded += async (_, _) => await window.RunAuditTest();
        else if (e.Args.Contains("--node-actions-test")) window.Loaded += async (_, _) => await window.RunNodeActionsTest();
        else if (e.Args.Contains("--region-editor-test")) window.Loaded += async (_, _) => await window.RunRegionEditorTest();
        else if (e.Args.Contains("--layer-prompts-test")) window.Loaded += async (_, _) => await window.RunLayerPromptsTest();
        else if (e.Args.Contains("--layers-test")) window.Loaded += async (_, _) => await window.RunLayersTest();
        else if (e.Args.Contains("--layer-order-test")) window.Loaded += async (_, _) => await window.RunLayerOrderTest();
        else if (e.Args.Contains("--layer-merge-test")) window.Loaded += async (_, _) => await window.RunLayerMergeTest();
        else if (e.Args.Contains("--window-test")) window.Loaded += async (_, _) => await window.RunWindowTest();
        else if (e.Args.Contains("--collections-test")) window.Loaded += async (_, _) => await window.RunCollectionsTest();
        else if (e.Args.Contains("--outline-test")) window.Loaded += async (_, _) => await window.RunOutlineTest();
        else if (e.Args.Contains("--islands-test")) window.Loaded += async (_, _) => await window.RunIslandsTest();
        else if (e.Args.Contains("--node-preview-test")) window.Loaded += async (_, _) => await window.RunNodePreviewTest();
        else if (e.Args.Contains("--license-test")) window.Loaded += async (_, _) => await window.RunLicenseTest();
        else if (e.Args.Any(File.Exists)) shell.Loaded += async (_, _) => await shell.OpenFiles(e.Args.Where(File.Exists));
        shell.Show();
        if(connection!=null)_=connection.Listen(shell);
    }
}
