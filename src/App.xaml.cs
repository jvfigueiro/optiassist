using System;
using System.IO;
using System.Text;
using System.Security.Principal;
using System.Windows;

namespace OptiAssist
{
    public class StartupArguments
    {
        public bool Portable { get; set; }
        public bool PowerShellMode { get; set; }
        public bool Uninstall { get; set; }
        public bool Help { get; set; }
        public string LanguageOverride { get; set; }
        public string ThemeOverride { get; set; }
        public string InitialTab { get; set; }

        public StartupArguments()
        {
            LanguageOverride = "";
            ThemeOverride = "";
            InitialTab = "";
        }

        public static StartupArguments Parse(string[] args)
        {
            StartupArguments parsed = new StartupArguments();
            if (args == null || args.Length == 0) return parsed;

            for (int i = 0; i < args.Length; i++)
            {
                string raw = (args[i] ?? "").Trim();
                if (string.IsNullOrEmpty(raw)) continue;

                string lower = raw.ToLowerInvariant();
                if (lower == "--portable" || lower == "-portable" || lower == "/portable" || lower == "-p")
                {
                    parsed.Portable = true;
                }
                else if (lower == "--ps" || lower == "-ps" || lower == "/ps" || lower == "--bootstrapper")
                {
                    parsed.PowerShellMode = true;
                    parsed.Portable = true;
                }
                else if (lower == "--uninstall" || lower == "-uninstall" || lower == "/uninstall")
                {
                    parsed.Uninstall = true;
                }
                else if (lower == "--help" || lower == "-help" || lower == "-h" || lower == "/?" || lower == "/help")
                {
                    parsed.Help = true;
                }
                else if (lower == "--dark" || lower == "-dark" || lower == "/dark")
                {
                    parsed.ThemeOverride = "Dark";
                }
                else if (lower == "--light" || lower == "-light" || lower == "/light")
                {
                    parsed.ThemeOverride = "Light";
                }
                else if (lower.StartsWith("--lang=", StringComparison.Ordinal) || lower.StartsWith("-lang=", StringComparison.Ordinal))
                {
                    int eq = raw.IndexOf('=');
                    if (eq >= 0 && eq + 1 < raw.Length) parsed.LanguageOverride = raw.Substring(eq + 1).Trim();
                }
                else if ((lower == "--lang" || lower == "-lang" || lower == "/lang") && i + 1 < args.Length)
                {
                    parsed.LanguageOverride = (args[++i] ?? "").Trim();
                }
                else if (lower.StartsWith("--theme=", StringComparison.Ordinal) || lower.StartsWith("-theme=", StringComparison.Ordinal))
                {
                    int eq = raw.IndexOf('=');
                    if (eq >= 0 && eq + 1 < raw.Length) parsed.ThemeOverride = raw.Substring(eq + 1).Trim();
                }
                else if ((lower == "--theme" || lower == "-theme" || lower == "/theme") && i + 1 < args.Length)
                {
                    parsed.ThemeOverride = (args[++i] ?? "").Trim();
                }
                else if (lower.StartsWith("--tab=", StringComparison.Ordinal) || lower.StartsWith("-tab=", StringComparison.Ordinal))
                {
                    int eq = raw.IndexOf('=');
                    if (eq >= 0 && eq + 1 < raw.Length) parsed.InitialTab = raw.Substring(eq + 1).Trim();
                }
                else if ((lower == "--tab" || lower == "-tab" || lower == "/tab") && i + 1 < args.Length)
                {
                    parsed.InitialTab = (args[++i] ?? "").Trim();
                }
            }

            return parsed;
        }

        public static string QuoteArgsForElevation(string[] args)
        {
            if (args == null || args.Length == 0) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                string a = args[i] ?? "";
                if (a.IndexOf(' ') >= 0 || a.IndexOf('"') >= 0)
                {
                    sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
                }
                else
                {
                    sb.Append(a);
                }
            }
            return sb.ToString();
        }
    }

    public partial class App : Application
    {
        public static StartupArguments CurrentStartupArgs = new StartupArguments();

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            CurrentStartupArgs = StartupArguments.Parse(e.Args);

            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                Exception ex = args.ExceptionObject as Exception;
                MessageBox.Show("Critical system error:\n\n" + (ex != null ? ex.Message : "Unknown"),
                    "OptiAssist - Critical Error", MessageBoxButton.OK, MessageBoxImage.Error);
            };

            DispatcherUnhandledException += (s, args) =>
            {
                MessageBox.Show("Unhandled exception:\n\n" + args.Exception.Message,
                    "OptiAssist - Exception", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            if (CurrentStartupArgs.Help)
            {
                string helpText =
                    "OptiAssist Command-Line Arguments:\n\n" +
                    "  --portable          Launch directly in Portable Mode (skips first-run installer wizard)\n" +
                    "  --ps                PowerShell bootstrapper mode (implies --portable, hides local folders, shows BETA)\n" +
                    "  --lang <code>       Override session UI language (e.g. en-US, pt-BR)\n" +
                    "  --dark | --light    Override session visual theme\n" +
                    "  --tab <name>        Open a specific section on startup (dashboard, tools, security, compat, optiboost, toolbox, cleaner, apps, startup, pcassist, report)\n" +
                    "  --uninstall         Run OptiAssist system uninstaller\n" +
                    "  --help              Display this help message";
                MessageBox.Show(helpText, "OptiAssist - CLI Options", MessageBoxButton.OK, MessageBoxImage.Information);
                this.Shutdown();
                return;
            }

            if (!IsRunningAsAdministrator())
            {
                try
                {
                    AppSettings settings = SettingsHelper.Load();
                    string lang = !string.IsNullOrEmpty(CurrentStartupArgs.LanguageOverride)
                        ? CurrentStartupArgs.LanguageOverride
                        : LocalizationHelper.ResolveEffectiveLanguage(settings != null ? settings.Language : "auto");
                    LocalizationHelper.LoadLanguage(lang);
                }
                catch { }

                try
                {
                    System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName,
                        UseShellExecute = true,
                        Verb = "runas"
                    };

                    if (e.Args != null && e.Args.Length > 0)
                    {
                        psi.Arguments = StartupArguments.QuoteArgsForElevation(e.Args);
                    }

                    System.Diagnostics.Process.Start(psi);
                    this.Shutdown();
                    return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    string title = LocalizationHelper.Get("Msg_AdminRequiredTitle", "OptiAssist - Administrator Permission Required");
                    string message = LocalizationHelper.Get("Msg_AdminRequiredBody",
                        "Administrator permission was refused or cancelled.\n\n" +
                        "OptiAssist is a system maintenance, diagnostic, and post-installation utility that requires administrative privileges to operate.\n\n" +
                        "Please grant Administrator privileges when prompted to use OptiAssist.");

                    MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    this.Shutdown();
                    return;
                }
                catch (Exception ex)
                {
                    string title = LocalizationHelper.Get("Msg_AdminRequiredTitle", "OptiAssist - Administrator Permission Required");
                    MessageBox.Show("Failed to elevate to Administrator:\n\n" + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                    this.Shutdown();
                    return;
                }
            }

            if (CurrentStartupArgs.Uninstall)
            {
                try
                {
                    AppSettings settings = SettingsHelper.Load();
                    string lang = !string.IsNullOrEmpty(CurrentStartupArgs.LanguageOverride)
                        ? CurrentStartupArgs.LanguageOverride
                        : LocalizationHelper.ResolveEffectiveLanguage(settings != null ? settings.Language : "auto");
                    LocalizationHelper.LoadLanguage(lang);
                }
                catch { }

                AppDeploymentHelper.UninstallOptiAssist();
                this.Shutdown();
                return;
            }
        }

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
