using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.ServiceProcess;
using Microsoft.Win32;

namespace OptiAssist.Platform
{
    public enum SecurityFeatureLevel
    {
        Protected,
        Warning,
        Disabled,
        NotApplicable
    }

    public class SecurityFeatureItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string StatusText { get; set; }
        public string Description { get; set; }
        public SecurityFeatureLevel Level { get; set; }
        public string ActionLabel { get; set; }
        public string ActionTarget { get; set; }
    }

    public class WindowsSecuritySnapshot
    {
        public string OverallStatusBadge { get; set; }
        public SecurityFeatureLevel OverallLevel { get; set; }
        public string OverallHeadline { get; set; }
        public string OverallSubtitle { get; set; }
        public string ActiveAntivirusNames { get; set; }
        public string SignatureLastUpdated { get; set; }
        public int OsBuild { get; set; }
        public bool IsWindows11 { get; set; }
        public List<SecurityFeatureItem> Features { get; set; }

        public WindowsSecuritySnapshot()
        {
            OverallStatusBadge = "Unknown";
            OverallLevel = SecurityFeatureLevel.Warning;
            OverallHeadline = "";
            OverallSubtitle = "";
            ActiveAntivirusNames = "";
            SignatureLastUpdated = "";
            Features = new List<SecurityFeatureItem>();
        }
    }

    public static class WindowsSecurityInspector
    {
        private static string T(string key, string fallback)
        {
            return LocalizationHelper.Get(key, fallback);
        }

        /// <summary>
        /// Fast lightweight check used for the bottom status bar during startup hardware scan.
        /// </summary>
        public static string QuickDetectDefenderBadgeStatus(out SecurityFeatureLevel level)
        {
            level = SecurityFeatureLevel.Warning;
            try
            {
                List<string> thirdPartyAv = GetActiveThirdPartyAntivirusNames();
                bool serviceRunning = IsServiceRunning("WinDefend");

                bool? rtpWmi = null;
                bool? avWmi = null;
                try
                {
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                        @"root\Microsoft\Windows\Defender",
                        "SELECT AMServiceEnabled, AntivirusEnabled, RealTimeProtectionEnabled FROM MSFT_MpComputerStatus"))
                    {
                        foreach (ManagementObject mo in searcher.Get())
                        {
                            if (mo["AntivirusEnabled"] != null) avWmi = Convert.ToBoolean(mo["AntivirusEnabled"]);
                            if (mo["RealTimeProtectionEnabled"] != null) rtpWmi = Convert.ToBoolean(mo["RealTimeProtectionEnabled"]);
                            if (mo["AMServiceEnabled"] != null && Convert.ToBoolean(mo["AMServiceEnabled"])) serviceRunning = true;
                            break;
                        }
                    }
                }
                catch { }

                if (thirdPartyAv.Count > 0)
                {
                    level = SecurityFeatureLevel.Protected;
                    return "Active (" + thirdPartyAv[0] + ")";
                }

                bool policyDisabled = ReadDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", 0) == 1;
                bool rtpDisabledReg = ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", 0) == 1 ||
                                      ReadDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", 0) == 1;

                bool avEnabled = avWmi.HasValue ? avWmi.Value : (serviceRunning && !policyDisabled);
                bool rtpEnabled = rtpWmi.HasValue ? rtpWmi.Value : (avEnabled && !rtpDisabledReg);

                if (avEnabled && rtpEnabled)
                {
                    level = SecurityFeatureLevel.Protected;
                    return "Active";
                }
                if (avEnabled || serviceRunning)
                {
                    level = SecurityFeatureLevel.Warning;
                    return "Partial";
                }

                level = SecurityFeatureLevel.Disabled;
                return "Inactive";
            }
            catch
            {
                level = SecurityFeatureLevel.Warning;
                return "Unknown";
            }
        }

        /// <summary>
        /// Full inspection of Windows Defender and platform security controls for the Security Dashboard tab.
        /// </summary>
        public static WindowsSecuritySnapshot Inspect(HardwareSummary hw)
        {
            WindowsSecuritySnapshot snap = new WindowsSecuritySnapshot();
            int build = OptiAssist.Debloater.DebloaterEngine.GetWindowsBuildNumber();
            snap.OsBuild = build;
            snap.IsWindows11 = build >= 22000;
            bool is22H2Plus = build >= 22621;

            // 1. Antivirus & Defender WMI + SecurityCenter2
            List<string> thirdPartyAv = GetActiveThirdPartyAntivirusNames();
            bool winDefendRunning = IsServiceRunning("WinDefend");
            bool? amServiceEnabled = null;
            bool? avEnabledWmi = null;
            bool? rtpEnabledWmi = null;
            bool? tamperProtectedWmi = null;
            bool? nisEnabledWmi = null;
            string sigUpdatedStr = "";

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\Defender",
                    "SELECT AMServiceEnabled, AntivirusEnabled, RealTimeProtectionEnabled, IsTamperProtected, NISEnabled, AntispywareSignatureLastUpdated FROM MSFT_MpComputerStatus"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        if (mo["AMServiceEnabled"] != null) amServiceEnabled = Convert.ToBoolean(mo["AMServiceEnabled"]);
                        if (mo["AntivirusEnabled"] != null) avEnabledWmi = Convert.ToBoolean(mo["AntivirusEnabled"]);
                        if (mo["RealTimeProtectionEnabled"] != null) rtpEnabledWmi = Convert.ToBoolean(mo["RealTimeProtectionEnabled"]);
                        if (mo["IsTamperProtected"] != null) tamperProtectedWmi = Convert.ToBoolean(mo["IsTamperProtected"]);
                        if (mo["NISEnabled"] != null) nisEnabledWmi = Convert.ToBoolean(mo["NISEnabled"]);
                        if (mo["AntispywareSignatureLastUpdated"] != null)
                        {
                            try
                            {
                                string rawDt = mo["AntispywareSignatureLastUpdated"].ToString();
                                DateTime dt = ManagementDateTimeConverter.ToDateTime(rawDt);
                                if (dt.Year > 2000)
                                {
                                    sigUpdatedStr = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                                }
                            }
                            catch { }
                        }
                        break;
                    }
                }
            }
            catch { }

            bool policyDisabled = ReadDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", 0) == 1;
            bool rtpDisabledReg = ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", 0) == 1 ||
                                  ReadDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", 0) == 1;

            bool avEnabled = avEnabledWmi.HasValue ? avEnabledWmi.Value : (winDefendRunning && !policyDisabled);
            bool rtpEnabled = rtpEnabledWmi.HasValue ? rtpEnabledWmi.Value : (avEnabled && !rtpDisabledReg);
            snap.SignatureLastUpdated = sigUpdatedStr;

            // Overall summary & Feature 1: Defender Real-Time Protection
            if (thirdPartyAv.Count > 0)
            {
                string avList = string.Join(", ", thirdPartyAv.ToArray());
                snap.ActiveAntivirusNames = avList;
                snap.OverallLevel = SecurityFeatureLevel.Protected;
                snap.OverallStatusBadge = "Active (" + thirdPartyAv[0] + ")";
                snap.OverallHeadline = string.Format(T("Sec_Headline_ThirdParty", "Antivirus Protection Active ({0})"), avList);
                snap.OverallSubtitle = T("Sec_Sub_ThirdParty", "A third-party antivirus is registered and active in Windows Security Center; Microsoft Defender automatically operates in passive/standby mode.");

                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "defender-rtp",
                    Title = T("Sec_Feat_DefenderRtp_Title", "Microsoft Defender Antivirus (Real-Time Protection)"),
                    StatusText = string.Format(T("Sec_Status_ManagedThirdParty", "Passive ({0})"), thirdPartyAv[0]),
                    Description = T("Sec_Feat_DefenderRtp_ThirdPartyDesc", "Real-time scanning is handled by your third-party security suite."),
                    Level = SecurityFeatureLevel.Protected,
                    ActionLabel = T("Sec_Btn_OpenVirusThreat", "Virus & Threat Protection"),
                    ActionTarget = "windowsdefender://threat"
                });
            }
            else if (avEnabled && rtpEnabled)
            {
                snap.ActiveAntivirusNames = "Microsoft Defender Antivirus";
                snap.OverallLevel = SecurityFeatureLevel.Protected;
                snap.OverallStatusBadge = "Active";
                snap.OverallHeadline = T("Sec_Headline_Active", "Microsoft Defender Antivirus is Active & Protecting");
                snap.OverallSubtitle = !string.IsNullOrEmpty(sigUpdatedStr)
                    ? string.Format(T("Sec_Sub_ActiveWithSig", "Real-time protection and antimalware service are running normally. Signatures last updated: {0}."), sigUpdatedStr)
                    : T("Sec_Sub_Active", "Real-time protection and antimalware service (WinDefend) are running normally.");

                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "defender-rtp",
                    Title = T("Sec_Feat_DefenderRtp_Title", "Microsoft Defender Antivirus (Real-Time Protection)"),
                    StatusText = T("Status_Active", "Active"),
                    Description = (nisEnabledWmi == true)
                        ? T("Sec_Feat_DefenderRtp_ActiveNisDesc", "Real-time monitoring and Network Inspection System (NIS) are enabled and running.")
                        : T("Sec_Feat_DefenderRtp_ActiveDesc", "Real-time antimalware file and process monitoring is enabled and running."),
                    Level = SecurityFeatureLevel.Protected,
                    ActionLabel = T("Sec_Btn_OpenVirusThreat", "Virus & Threat Protection"),
                    ActionTarget = "windowsdefender://threat"
                });
            }
            else if (avEnabled || winDefendRunning || (amServiceEnabled == true))
            {
                snap.ActiveAntivirusNames = "Microsoft Defender Antivirus";
                snap.OverallLevel = SecurityFeatureLevel.Warning;
                snap.OverallStatusBadge = "Partial";
                snap.OverallHeadline = T("Sec_Headline_Partial", "Microsoft Defender Real-Time Protection is Off");
                snap.OverallSubtitle = T("Sec_Sub_Partial", "The Defender service is present, but Real-Time Protection is currently disabled. Malware will not be blocked automatically.");

                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "defender-rtp",
                    Title = T("Sec_Feat_DefenderRtp_Title", "Microsoft Defender Antivirus (Real-Time Protection)"),
                    StatusText = T("Sec_Status_RtpOff", "Real-Time Off"),
                    Description = T("Sec_Feat_DefenderRtp_OffDesc", "Antimalware service is running, but real-time monitoring is turned off."),
                    Level = SecurityFeatureLevel.Warning,
                    ActionLabel = T("Sec_Btn_OpenVirusThreat", "Virus & Threat Protection"),
                    ActionTarget = "windowsdefender://threat"
                });
            }
            else
            {
                snap.ActiveAntivirusNames = T("Sec_NoneDetected", "None active");
                snap.OverallLevel = SecurityFeatureLevel.Disabled;
                snap.OverallStatusBadge = "Inactive";
                snap.OverallHeadline = T("Sec_Headline_Disabled", "Antivirus Protection is Disabled");
                snap.OverallSubtitle = T("Sec_Sub_Disabled", "Microsoft Defender Antivirus is stopped or disabled by policy and no active third-party antivirus was detected.");

                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "defender-rtp",
                    Title = T("Sec_Feat_DefenderRtp_Title", "Microsoft Defender Antivirus (Real-Time Protection)"),
                    StatusText = T("Status_Inactive", "Inactive"),
                    Description = T("Sec_Feat_DefenderRtp_DisabledDesc", "WinDefend service is stopped or disabled via Group Policy and no third-party AV is active."),
                    Level = SecurityFeatureLevel.Disabled,
                    ActionLabel = T("Sec_Btn_OpenVirusThreat", "Virus & Threat Protection"),
                    ActionTarget = "windowsdefender://threat"
                });
            }

            // 2. Tamper Protection
            int tpReg = ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Features", "TamperProtection", -1);
            bool tamperOn = tamperProtectedWmi.HasValue ? tamperProtectedWmi.Value : (tpReg == 5 || tpReg == 1);
            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "tamper-protection",
                Title = T("Sec_Feat_Tamper_Title", "Defender Tamper Protection"),
                StatusText = tamperOn ? T("Status_Active", "Active") : T("Status_Inactive", "Inactive"),
                Description = tamperOn
                    ? T("Sec_Feat_Tamper_OnDesc", "Prevents unauthorized apps or scripts from disabling Defender security features via Registry or PowerShell.")
                    : T("Sec_Feat_Tamper_OffDesc", "Tamper Protection is off; Defender policies and real-time settings can be modified externally."),
                Level = tamperOn ? SecurityFeatureLevel.Protected : SecurityFeatureLevel.Warning,
                ActionLabel = T("Sec_Btn_OpenThreatSettings", "Threat Settings"),
                ActionTarget = "windowsdefender://threatsettings"
            });

            // 3. Smart App Control (Windows 11 22H2+)
            if (!is22H2Plus)
            {
                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "smart-app-control",
                    Title = T("Sec_Feat_Sac_Title", "Smart App Control (Windows 11)"),
                    StatusText = T("Sec_Status_NotAvailableWin10", "N/A (Win11 22H2+)"),
                    Description = T("Sec_Feat_Sac_NaDesc", "Smart App Control is only available on Windows 11 version 22H2 (Build 22621) and newer."),
                    Level = SecurityFeatureLevel.NotApplicable,
                    ActionLabel = "",
                    ActionTarget = ""
                });
            }
            else
            {
                int sacState = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", 0);
                if (sacState == 1)
                {
                    snap.Features.Add(new SecurityFeatureItem
                    {
                        Id = "smart-app-control",
                        Title = T("Sec_Feat_Sac_Title", "Smart App Control (Windows 11)"),
                        StatusText = T("Sec_Status_SacEnforced", "Active (Enforced)"),
                        Description = T("Sec_Feat_Sac_OnDesc", "Actively blocks untrusted or unsigned malicious executables using cloud code-signing intelligence."),
                        Level = SecurityFeatureLevel.Protected,
                        ActionLabel = T("Sec_Btn_OpenSac", "Smart App Control"),
                        ActionTarget = "windowsdefender://smartapp"
                    });
                }
                else if (sacState == 2)
                {
                    snap.Features.Add(new SecurityFeatureItem
                    {
                        Id = "smart-app-control",
                        Title = T("Sec_Feat_Sac_Title", "Smart App Control (Windows 11)"),
                        StatusText = T("Sec_Status_SacEval", "Evaluation Mode"),
                        Description = T("Sec_Feat_Sac_EvalDesc", "Windows is currently learning usage patterns to determine if Smart App Control can be enforced without blocking daily workflows."),
                        Level = SecurityFeatureLevel.Warning,
                        ActionLabel = T("Sec_Btn_OpenSac", "Smart App Control"),
                        ActionTarget = "windowsdefender://smartapp"
                    });
                }
                else
                {
                    snap.Features.Add(new SecurityFeatureItem
                    {
                        Id = "smart-app-control",
                        Title = T("Sec_Feat_Sac_Title", "Smart App Control (Windows 11)"),
                        StatusText = T("Status_Inactive", "Inactive"),
                        Description = T("Sec_Feat_Sac_OffDesc", "Smart App Control is turned off (default on upgraded systems, or manually disabled). By Windows design, re-enabling requires a clean install/reset."),
                        Level = SecurityFeatureLevel.Disabled,
                        ActionLabel = T("Sec_Btn_OpenSac", "Smart App Control"),
                        ActionTarget = "windowsdefender://smartapp"
                    });
                }
            }

            // 4. Microsoft Defender SmartScreen
            int gpoSmartScreen = ReadDword(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen", -1);
            string expSmartScreen = ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", "Warn");
            bool smartScreenOn = (gpoSmartScreen == 1) ||
                                 (gpoSmartScreen != 0 && !string.Equals(expSmartScreen, "Off", StringComparison.OrdinalIgnoreCase));
            string ssMode = string.Equals(expSmartScreen, "Block", StringComparison.OrdinalIgnoreCase) || string.Equals(expSmartScreen, "RequireAdmin", StringComparison.OrdinalIgnoreCase)
                ? T("Sec_Status_ActiveBlock", "Active (Block)")
                : (smartScreenOn ? T("Sec_Status_ActiveWarn", "Active (Warn)") : T("Status_Inactive", "Inactive"));
            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "smartscreen",
                Title = T("Sec_Feat_SmartScreen_Title", "Microsoft Defender SmartScreen (Apps & Files)"),
                StatusText = ssMode,
                Description = smartScreenOn
                    ? T("Sec_Feat_SmartScreen_OnDesc", "Checks unrecognized downloaded applications and scripts against Microsoft reputation servers before execution.")
                    : T("Sec_Feat_SmartScreen_OffDesc", "Reputation checks for downloaded apps and files are disabled; unrecognized binaries run without SmartScreen warnings."),
                Level = smartScreenOn ? SecurityFeatureLevel.Protected : SecurityFeatureLevel.Disabled,
                ActionLabel = T("Sec_Btn_OpenAppBrowser", "App & Browser Control"),
                ActionTarget = "windowsdefender://appbrowser"
            });

            // 5 & 6. Device Guard (VBS) & Core Isolation Memory Integrity (HVCI)
            int vbsStatus = -1; // 0 = Off, 1 = Enabled not running, 2 = Running
            bool hvciRunningWmi = false;
            bool credGuardRunningWmi = false;
            try
            {
                using (ManagementObjectSearcher dgSearcher = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\DeviceGuard",
                    "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard"))
                {
                    foreach (ManagementObject mo in dgSearcher.Get())
                    {
                        if (mo["VirtualizationBasedSecurityStatus"] != null)
                        {
                            vbsStatus = Convert.ToInt32(mo["VirtualizationBasedSecurityStatus"]);
                        }
                        uint[] running = mo["SecurityServicesRunning"] as uint[];
                        if (running != null)
                        {
                            for (int i = 0; i < running.Length; i++)
                            {
                                if (running[i] == 1) credGuardRunningWmi = true;
                                if (running[i] == 2) hvciRunningWmi = true;
                            }
                        }
                        else
                        {
                            int[] runningInt = mo["SecurityServicesRunning"] as int[];
                            if (runningInt != null)
                            {
                                for (int i = 0; i < runningInt.Length; i++)
                                {
                                    if (runningInt[i] == 1) credGuardRunningWmi = true;
                                    if (runningInt[i] == 2) hvciRunningWmi = true;
                                }
                            }
                        }
                        break;
                    }
                }
            }
            catch { }

            int hvciReg = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0);
            int vbsReg = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", 0);

            bool vbsRunning = (vbsStatus == 2);
            bool vbsConfigured = (vbsStatus == 1) || (!vbsRunning && (vbsReg == 1 || hvciReg == 1));

            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "device-guard-vbs",
                Title = T("Sec_Feat_Vbs_Title", "Device Guard (Virtualization-Based Security / VBS)"),
                StatusText = vbsRunning
                    ? (credGuardRunningWmi ? T("Sec_Status_RunningCredGuard", "Running (+ Credential Guard)") : T("Sec_Status_Running", "Running"))
                    : (vbsConfigured ? T("Sec_Status_ConfiguredNotRunning", "Configured (Not Running)") : T("Status_Inactive", "Inactive")),
                Description = vbsRunning
                    ? T("Sec_Feat_Vbs_OnDesc", "Hardware virtualization isolates sensitive Windows security subsystems in a protected hypervisor enclave.")
                    : T("Sec_Feat_Vbs_OffDesc", "Virtualization-Based Security is inactive (reduces CPU/gaming overhead, or hardware virtualization is disabled in BIOS)."),
                Level = vbsRunning ? SecurityFeatureLevel.Protected : (vbsConfigured ? SecurityFeatureLevel.Warning : SecurityFeatureLevel.Disabled),
                ActionLabel = T("Sec_Btn_OpenCoreIsolation", "Core Isolation"),
                ActionTarget = "windowsdefender://coreisolation"
            });

            bool hvciActive = hvciRunningWmi || (vbsStatus < 0 && hvciReg == 1);
            bool hvciPendingOrBlocked = !hvciActive && hvciReg == 1;
            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "hvci-memory-integrity",
                Title = T("Sec_Feat_Hvci_Title", "Core Isolation — Memory Integrity (HVCI)"),
                StatusText = hvciActive
                    ? T("Status_Active", "Active")
                    : (hvciPendingOrBlocked ? T("Sec_Status_PendingReboot", "Enabled (Reboot / Check Drivers)") : T("Status_Inactive", "Inactive")),
                Description = hvciActive
                    ? T("Sec_Feat_Hvci_OnDesc", "Hypervisor-protected code integrity prevents untrusted kernel-mode drivers and code injection.")
                    : T("Sec_Feat_Hvci_OffDesc", "Memory Integrity is off (often disabled for maximum gaming FPS or legacy driver compatibility)."),
                Level = hvciActive ? SecurityFeatureLevel.Protected : (hvciPendingOrBlocked ? SecurityFeatureLevel.Warning : SecurityFeatureLevel.Disabled),
                ActionLabel = T("Sec_Btn_OpenCoreIsolation", "Core Isolation"),
                ActionTarget = "windowsdefender://coreisolation"
            });

            // 7. Kernel-mode Hardware-enforced Stack Protection (Win11 22H2+)
            if (!is22H2Plus)
            {
                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "kernel-shadow-stacks",
                    Title = T("Sec_Feat_ShadowStacks_Title", "Kernel-mode Hardware-enforced Stack Protection"),
                    StatusText = T("Sec_Status_NotAvailableWin10", "N/A (Win11 22H2+)"),
                    Description = T("Sec_Feat_ShadowStacks_NaDesc", "Requires Windows 11 22H2+ and a CPU supporting Intel CET or AMD Shadow Stacks."),
                    Level = SecurityFeatureLevel.NotApplicable,
                    ActionLabel = "",
                    ActionTarget = ""
                });
            }
            else
            {
                int kss = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\KernelShadowStacks", "Enabled", 0);
                snap.Features.Add(new SecurityFeatureItem
                {
                    Id = "kernel-shadow-stacks",
                    Title = T("Sec_Feat_ShadowStacks_Title", "Kernel-mode Hardware-enforced Stack Protection"),
                    StatusText = (kss == 1) ? T("Status_Active", "Active") : T("Status_Inactive", "Inactive"),
                    Description = (kss == 1)
                        ? T("Sec_Feat_ShadowStacks_OnDesc", "Uses CPU shadow stack hardware to protect kernel return addresses against ROP exploits.")
                        : T("Sec_Feat_ShadowStacks_OffDesc", "Disabled (or unsupported by CPU / turned off for anti-cheat compatibility)."),
                    Level = (kss == 1) ? SecurityFeatureLevel.Protected : SecurityFeatureLevel.Warning,
                    ActionLabel = T("Sec_Btn_OpenCoreIsolation", "Core Isolation"),
                    ActionTarget = "windowsdefender://coreisolation"
                });
            }

            // 8. Windows Defender Firewall
            bool fwService = IsServiceRunning("mpssvc");
            bool fwDomain = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile", "EnableFirewall", 1) == 1;
            bool fwPrivate = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall", 1) == 1;
            bool fwPublic = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile", "EnableFirewall", 1) == 1;

            SecurityFeatureLevel fwLevel;
            string fwStatusText;
            if (!fwService || (!fwDomain && !fwPrivate && !fwPublic))
            {
                fwLevel = SecurityFeatureLevel.Disabled;
                fwStatusText = T("Status_Inactive", "Inactive");
            }
            else if (fwDomain && fwPrivate && fwPublic)
            {
                fwLevel = SecurityFeatureLevel.Protected;
                fwStatusText = T("Sec_Status_FwAllProfiles", "Active (All Profiles)");
            }
            else
            {
                fwLevel = SecurityFeatureLevel.Warning;
                fwStatusText = T("Sec_Status_FwPartial", "Partial (Some Profiles Off)");
            }

            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "defender-firewall",
                Title = T("Sec_Feat_Firewall_Title", "Windows Defender Firewall"),
                StatusText = fwStatusText,
                Description = string.Format(
                    T("Sec_Feat_Firewall_Desc", "Service (mpssvc): {0}  •  Domain: {1}  •  Private: {2}  •  Public: {3}"),
                    fwService ? T("Status_Active", "Active") : T("Status_Inactive", "Inactive"),
                    fwDomain ? "ON" : "OFF",
                    fwPrivate ? "ON" : "OFF",
                    fwPublic ? "ON" : "OFF"),
                Level = fwLevel,
                ActionLabel = T("Sec_Btn_OpenFirewall", "Firewall & Network"),
                ActionTarget = "windowsdefender://network"
            });

            // 9. BitLocker / Device Encryption
            string blRaw = (hw != null && !string.IsNullOrEmpty(hw.BitLockerStatus)) ? hw.BitLockerStatus : "";
            bool blActive = (hw != null && hw.BitLockerActive) ||
                            blRaw.StartsWith("Active", StringComparison.OrdinalIgnoreCase) ||
                            blRaw.StartsWith("Ativo", StringComparison.OrdinalIgnoreCase);
            bool blUnsupported = blRaw.IndexOf("Unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 blRaw.IndexOf("Not supported", StringComparison.OrdinalIgnoreCase) >= 0;
            int preventAutoBl = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", 0);

            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "bitlocker",
                Title = T("Sec_Feat_BitLocker_Title", "BitLocker / Device Drive Encryption (OS Volume)"),
                StatusText = blActive
                    ? T("Status_Active", "Active")
                    : (blUnsupported ? T("Status_NotSupported", "Unavailable/Not supported") : T("Status_Inactive", "Inactive")),
                Description = blActive
                    ? T("Sec_Feat_BitLocker_OnDesc", "System volume is encrypted and protected against offline data theft.")
                    : (preventAutoBl == 1
                        ? T("Sec_Feat_BitLocker_PreventDesc", "Drive is unencrypted and automatic silent Device Encryption is blocked (PreventDeviceEncryption=1).")
                        : T("Sec_Feat_BitLocker_OffDesc", "System volume is currently unencrypted.")),
                Level = blActive ? SecurityFeatureLevel.Protected : (blUnsupported ? SecurityFeatureLevel.NotApplicable : SecurityFeatureLevel.Warning),
                ActionLabel = T("Sec_Btn_OpenBitLocker", "BitLocker Settings"),
                ActionTarget = "bitlocker"
            });

            // 10. UEFI Secure Boot & TPM
            int sbReg = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled", -1);
            bool sbOn = (hw != null && hw.SecureBootActive) || sbReg == 1;
            bool isLegacyBios = (hw != null && !hw.IsUefi && !string.IsNullOrEmpty(hw.FirmwareMode)) || sbReg == -1;

            string tpmText = (hw != null && !string.IsNullOrEmpty(hw.TpmStatus)) ? hw.TpmStatus : "";
            bool tpmOn = (hw != null && hw.TpmActive) ||
                         tpmText.StartsWith("Available", StringComparison.OrdinalIgnoreCase) ||
                         tpmText.StartsWith("Disponível", StringComparison.OrdinalIgnoreCase);

            SecurityFeatureLevel platSecLevel = (sbOn && tpmOn)
                ? SecurityFeatureLevel.Protected
                : ((sbOn || tpmOn) ? SecurityFeatureLevel.Warning : SecurityFeatureLevel.Disabled);

            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "secureboot-tpm",
                Title = T("Sec_Feat_PlatBoot_Title", "Platform Boot Security (UEFI Secure Boot & TPM)"),
                StatusText = (sbOn && tpmOn)
                    ? T("Sec_Status_SbTpmReady", "Secure Boot + TPM Active")
                    : (sbOn ? T("Sec_Status_SbOnly", "Secure Boot On / No TPM") : (tpmOn ? T("Sec_Status_TpmOnly", "TPM Ready / Secure Boot Off") : T("Status_Inactive", "Inactive"))),
                Description = string.Format(
                    T("Sec_Feat_PlatBoot_Desc", "Secure Boot: {0}  •  TPM: {1}"),
                    sbOn ? T("Status_Active", "Active") : (isLegacyBios ? "Legacy BIOS" : T("Status_Inactive", "Inactive")),
                    tpmOn ? (string.IsNullOrEmpty(tpmText) ? T("Status_Available", "Available") : tpmText) : T("Status_NotSupported", "Unavailable/Not supported")),
                Level = platSecLevel,
                ActionLabel = T("Sec_Btn_OpenTpm", "Open TPM (tpm.msc)"),
                ActionTarget = "tpm.msc"
            });

            // 11. User Account Control (UAC)
            int enableLua = ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", 1);
            int consentAdmin = ReadDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin", 5);
            SecurityFeatureLevel uacLevel = (enableLua == 0)
                ? SecurityFeatureLevel.Disabled
                : (consentAdmin == 0 ? SecurityFeatureLevel.Warning : SecurityFeatureLevel.Protected);
            string uacStatus = (enableLua == 0)
                ? T("Status_Inactive", "Inactive")
                : (consentAdmin == 0 ? T("Sec_Status_UacSilent", "Enabled (No Prompt)") : T("Status_Active", "Active"));

            snap.Features.Add(new SecurityFeatureItem
            {
                Id = "uac",
                Title = T("Sec_Feat_Uac_Title", "User Account Control (UAC)"),
                StatusText = uacStatus,
                Description = (enableLua == 0)
                    ? T("Sec_Feat_Uac_OffDesc", "UAC (EnableLUA=0) is disabled; processes run with administrative privileges without elevation isolation.")
                    : (consentAdmin == 0
                        ? T("Sec_Feat_Uac_SilentDesc", "UAC is enabled, but administrators elevate silently without confirmation prompts.")
                        : T("Sec_Feat_Uac_OnDesc", "Administrative operations require explicit elevation confirmation before modifying system settings.")),
                Level = uacLevel,
                ActionLabel = T("Sec_Btn_OpenUac", "UAC Settings"),
                ActionTarget = "UserAccountControlSettings.exe"
            });

            return snap;
        }

        public static void LaunchSecurityTarget(string actionTarget, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(actionTarget)) return;
            try
            {
                if (log != null) log("[SECURITY] Opening security target: " + actionTarget);

                if (string.Equals(actionTarget, "bitlocker", StringComparison.OrdinalIgnoreCase))
                {
                    ShortcutsHelper.OpenBitLockerSettings();
                    return;
                }

                if (actionTarget.StartsWith("windowsdefender:", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(actionTarget) { UseShellExecute = true });
                        return;
                    }
                    catch
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", actionTarget) { UseShellExecute = true });
                        return;
                    }
                }

                ShortcutsHelper.OpenWindowsTool(actionTarget);
            }
            catch (Exception ex)
            {
                OptiDialog.Show(
                    string.Format(LocalizationHelper.Get("Msg_ToolOpenError", "Unable to start command '{0}': {1}"), actionTarget, ex.Message),
                    "OptiAssist",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }

        private static List<string> GetActiveThirdPartyAntivirusNames()
        {
            List<string> list = new List<string>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\SecurityCenter2",
                    "SELECT displayName, productState FROM AntiVirusProduct"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        string name = mo["displayName"] != null ? mo["displayName"].ToString().Trim() : "";
                        if (string.IsNullOrEmpty(name)) continue;
                        if (name.IndexOf("Windows Defender", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("Microsoft Defender", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            continue;
                        }

                        int state = mo["productState"] != null ? Convert.ToInt32(mo["productState"]) : 0;
                        // Bitmask 0x1000 in SecurityCenter2 indicates active/enabled scanner
                        if ((state & 0xF000) == 0x1000)
                        {
                            if (!list.Contains(name)) list.Add(name);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static bool IsServiceRunning(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    return sc.Status == ServiceControllerStatus.Running;
                }
            }
            catch
            {
                return false;
            }
        }

        private static int ReadDword(RegistryKey root, string subKey, string name, int fallback)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(subKey, false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(name, null);
                        if (v != null) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
                    }
                }
            }
            catch { }
            return fallback;
        }

        private static string ReadString(RegistryKey root, string subKey, string name, string fallback)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(subKey, false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(name, null);
                        if (v != null) return Convert.ToString(v, CultureInfo.InvariantCulture);
                    }
                }
            }
            catch { }
            return fallback;
        }
    }
}
