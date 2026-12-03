using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OptiAssist
{
    public class GitHubUpdateResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseName { get; set; }
        public string HtmlUrl { get; set; }
        public string PublishedAt { get; set; }
        public string ReleaseNotes { get; set; }
        public string DownloadUrl { get; set; }
        public string AssetName { get; set; }
        public bool IsUpdateAvailable { get; set; }

        public GitHubUpdateResult()
        {
            CurrentVersion = "";
            LatestVersion = "";
            ReleaseName = "";
            HtmlUrl = "https://github.com/jvfigueiro/optiassist/releases";
            PublishedAt = "";
            ReleaseNotes = "";
            DownloadUrl = "";
            AssetName = "";
            ErrorMessage = "";
        }
    }

    public static class GitHubUpdateChecker
    {
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/jvfigueiro/optiassist/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/jvfigueiro/optiassist/releases";

        public static string GetCurrentVersion()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                object[] attrs = asm.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                if (attrs != null && attrs.Length > 0)
                {
                    AssemblyInformationalVersionAttribute info = attrs[0] as AssemblyInformationalVersionAttribute;
                    if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                    {
                        return info.InformationalVersion.Trim();
                    }
                }
                Version v = asm.GetName().Version;
                if (v != null) return v.ToString();
            }
            catch { }
            return "1.2.S7";
        }

        public static GitHubUpdateResult CheckLatestRelease()
        {
            GitHubUpdateResult result = new GitHubUpdateResult();
            result.CurrentVersion = GetCurrentVersion();

            try
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                catch { }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(LatestReleaseApiUrl);
                req.Method = "GET";
                req.Accept = "application/vnd.github+json";
                req.UserAgent = "OptiAssist/" + result.CurrentVersion;
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string json = reader.ReadToEnd();
                    ParseReleaseJson(json, result);
                }

                if (string.IsNullOrEmpty(result.LatestVersion))
                {
                    result.Success = false;
                    result.ErrorMessage = "Release tag_name was not found in GitHub response.";
                    return result;
                }

                result.IsUpdateAvailable = CompareVersions(result.LatestVersion, result.CurrentVersion) > 0;
                result.Success = true;
                return result;
            }
            catch (WebException wex)
            {
                result.Success = false;
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    result.ErrorMessage = string.Format("HTTP {0}: {1}", (int)errResp.StatusCode, errResp.StatusDescription);
                }
                else
                {
                    result.ErrorMessage = wex.Message;
                }
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        public static void ParseReleaseJson(string json, GitHubUpdateResult target)
        {
            if (string.IsNullOrEmpty(json) || target == null) return;

            // Restrict top-level scalar extraction to text before "assets" so nested asset "name" doesn't shadow release "name"
            int assetsIdx = json.IndexOf("\"assets\"", StringComparison.Ordinal);
            string headerJson = assetsIdx > 0 ? json.Substring(0, assetsIdx) : json;

            string tag = ExtractJsonString(headerJson, "tag_name");
            if (!string.IsNullOrEmpty(tag))
            {
                target.LatestVersion = tag.Trim().TrimStart('v', 'V');
            }

            string relName = ExtractJsonString(headerJson, "name");
            if (!string.IsNullOrEmpty(relName))
            {
                target.ReleaseName = relName.Trim();
            }

            string htmlUrl = ExtractJsonString(headerJson, "html_url");
            if (!string.IsNullOrEmpty(htmlUrl))
            {
                target.HtmlUrl = htmlUrl.Trim();
            }

            string pub = ExtractJsonString(headerJson, "published_at");
            if (!string.IsNullOrEmpty(pub))
            {
                DateTime dt;
                if (DateTime.TryParse(pub, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out dt))
                {
                    target.PublishedAt = dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
                else
                {
                    target.PublishedAt = pub.Trim();
                }
            }

            string body = ExtractJsonString(headerJson, "body");
            if (!string.IsNullOrEmpty(body))
            {
                target.ReleaseNotes = body.Replace("\r\n", "\n").Trim();
            }

            if (assetsIdx > 0)
            {
                string assetsSection = json.Substring(assetsIdx);
                MatchCollection urls = Regex.Matches(assetsSection, "\"browser_download_url\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"");
                string fallbackUrl = "";
                for (int i = 0; i < urls.Count; i++)
                {
                    string u = UnescapeJsonString(urls[i].Groups[1].Value);
                    if (string.IsNullOrEmpty(u)) continue;
                    if (string.IsNullOrEmpty(fallbackUrl)) fallbackUrl = u;

                    if (u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                        u.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
                        u.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        target.DownloadUrl = u;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(target.DownloadUrl))
                {
                    target.DownloadUrl = fallbackUrl;
                }

                if (!string.IsNullOrEmpty(target.DownloadUrl))
                {
                    int slash = target.DownloadUrl.LastIndexOf('/');
                    if (slash >= 0 && slash + 1 < target.DownloadUrl.Length)
                    {
                        target.AssetName = target.DownloadUrl.Substring(slash + 1);
                    }
                }
            }
        }

        /// <summary>
        /// Compares version strings including custom alphanumeric tokens (e.g. "1.2.S8" > "1.2.S7", "1.3.0" > "1.2.S7").
        /// Returns > 0 if versionA > versionB, 0 if equal, < 0 if versionA < versionB.
        /// </summary>
        public static int CompareVersions(string versionA, string versionB)
        {
            string a = (versionA ?? "").Trim().TrimStart('v', 'V');
            string b = (versionB ?? "").Trim().TrimStart('v', 'V');

            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 0;

            string[] partsA = a.Split(new char[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            string[] partsB = b.Split(new char[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);

            int max = Math.Max(partsA.Length, partsB.Length);
            for (int i = 0; i < max; i++)
            {
                string tokA = i < partsA.Length ? partsA[i] : "0";
                string tokB = i < partsB.Length ? partsB[i] : "0";

                int cmp = CompareVersionToken(tokA, tokB);
                if (cmp != 0) return cmp;
            }

            return 0;
        }

        private static int CompareVersionToken(string tokA, string tokB)
        {
            int numA;
            int numB;
            bool isNumA = int.TryParse(tokA, NumberStyles.Integer, CultureInfo.InvariantCulture, out numA);
            bool isNumB = int.TryParse(tokB, NumberStyles.Integer, CultureInfo.InvariantCulture, out numB);

            if (isNumA && isNumB)
            {
                return numA.CompareTo(numB);
            }

            List<string> segsA = SplitAlphaNumeric(tokA);
            List<string> segsB = SplitAlphaNumeric(tokB);
            int max = Math.Max(segsA.Count, segsB.Count);

            for (int i = 0; i < max; i++)
            {
                string sA = i < segsA.Count ? segsA[i] : "";
                string sB = i < segsB.Count ? segsB[i] : "";

                int nA;
                int nB;
                bool bA = int.TryParse(sA, NumberStyles.Integer, CultureInfo.InvariantCulture, out nA);
                bool bB = int.TryParse(sB, NumberStyles.Integer, CultureInfo.InvariantCulture, out nB);

                if (bA && bB)
                {
                    int c = nA.CompareTo(nB);
                    if (c != 0) return c;
                }
                else
                {
                    int c = string.Compare(sA, sB, StringComparison.OrdinalIgnoreCase);
                    if (c != 0) return c;
                }
            }

            return 0;
        }

        private static List<string> SplitAlphaNumeric(string token)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(token)) return list;

            MatchCollection matches = Regex.Matches(token, @"\d+|[A-Za-z]+");
            for (int i = 0; i < matches.Count; i++)
            {
                list.Add(matches[i].Value);
            }
            return list;
        }

        private static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return "";
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"";
            Match m = Regex.Match(json, pattern);
            if (!m.Success) return "";
            return UnescapeJsonString(m.Groups[1].Value);
        }

        private static string UnescapeJsonString(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\\' && i + 1 < raw.Length)
                {
                    char next = raw[++i];
                    if (next == 'n') sb.Append('\n');
                    else if (next == 'r') sb.Append('\r');
                    else if (next == 't') sb.Append('\t');
                    else if (next == '"' || next == '\\' || next == '/') sb.Append(next);
                    else if (next == 'u' && i + 4 < raw.Length)
                    {
                        string hex = raw.Substring(i + 1, 4);
                        int code;
                        if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append("\\u");
                        }
                    }
                    else
                    {
                        sb.Append(next);
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        public static void ShowUpdateResultDialog(Window owner, GitHubUpdateResult res, Action<string> log = null)
        {
            if (res == null) return;

            if (!res.Success)
            {
                string errMsg = string.Format(
                    LocalizationHelper.Get("Update_Msg_Error", "Could not check for updates on GitHub:\n\n{0}\n\nDo you want to open the GitHub Releases page in your browser?"),
                    res.ErrorMessage);
                MessageBoxResult choice = OptiDialog.Show(
                    owner,
                    errMsg,
                    LocalizationHelper.Get("Update_Title", "OptiAssist - Check for Updates"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (choice == MessageBoxResult.Yes)
                {
                    OpenUrlSafe(ReleasesPageUrl, log);
                }
                return;
            }

            if (!res.IsUpdateAvailable)
            {
                string upToDateMsg = string.Format(
                    LocalizationHelper.Get("Update_Msg_UpToDate", "You are already using the latest version of OptiAssist (v{0}).\n\nLatest GitHub release: v{1}"),
                    res.CurrentVersion,
                    res.LatestVersion);
                OptiDialog.Show(
                    owner,
                    upToDateMsg,
                    LocalizationHelper.Get("Update_Title", "OptiAssist - Check for Updates"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            Window win = new Window
            {
                Title = LocalizationHelper.Get("Update_AvailableTitle", "OptiAssist - Update Available"),
                Width = 580,
                Height = 440,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                ResizeMode = ResizeMode.CanResize,
                WindowStyle = WindowStyle.None
            };

            Grid root = new Grid { Margin = new Thickness(18) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            StackPanel hdr = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            TextBlock tbHeader = new TextBlock
            {
                Text = "🚀 " + LocalizationHelper.Get("Update_AvailableHeader", "A new version of OptiAssist is available!"),
                FontSize = 15,
                FontWeight = FontWeights.Bold
            };
            tbHeader.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccent");
            hdr.Children.Add(tbHeader);

            string verMeta = string.Format(
                LocalizationHelper.Get("Update_VersionMetaFmt", "Current: v{0}   →   Latest: v{1}{2}"),
                res.CurrentVersion,
                res.LatestVersion,
                string.IsNullOrEmpty(res.PublishedAt) ? "" : "   (" + res.PublishedAt + ")");
            TextBlock tbMeta = new TextBlock
            {
                Text = verMeta,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 4, 0, 0)
            };
            tbMeta.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            hdr.Children.Add(tbMeta);

            Grid.SetRow(hdr, 0);
            root.Children.Add(hdr);

            Border notesCard = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12)
            };
            notesCard.SetResourceReference(Border.BackgroundProperty, "BrushBgCard");
            notesCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorderCard");

            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            TextBlock tbNotes = new TextBlock
            {
                Text = string.IsNullOrEmpty(res.ReleaseNotes)
                    ? (string.IsNullOrEmpty(res.ReleaseName) ? ("Release v" + res.LatestVersion) : res.ReleaseName)
                    : res.ReleaseNotes,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5,
                LineHeight = 18
            };
            tbNotes.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextPrimary");
            sv.Content = tbNotes;
            notesCard.Child = sv;

            Grid.SetRow(notesCard, 1);
            root.Children.Add(notesCard);

            WrapPanel footer = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            if (!string.IsNullOrEmpty(res.DownloadUrl))
            {
                Button btnDownload = new Button
                {
                    Content = "⬇️ " + (string.IsNullOrEmpty(res.AssetName)
                        ? LocalizationHelper.Get("Update_Btn_Download", "Download Release")
                        : string.Format(LocalizationHelper.Get("Update_Btn_DownloadAssetFmt", "Download ({0})"), res.AssetName)),
                    Height = 30,
                    Padding = new Thickness(14, 0, 14, 0),
                    Margin = new Thickness(0, 0, 8, 0),
                    Cursor = Cursors.Hand
                };
                btnDownload.SetResourceReference(Button.StyleProperty, "BtnAccent");
                btnDownload.Click += (s, e) => OpenUrlSafe(res.DownloadUrl, log);
                footer.Children.Add(btnDownload);
            }

            Button btnReleasePage = new Button
            {
                Content = "🌐 " + LocalizationHelper.Get("Update_Btn_ViewRelease", "View on GitHub"),
                Height = 30,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand
            };
            btnReleasePage.SetResourceReference(Button.StyleProperty, string.IsNullOrEmpty(res.DownloadUrl) ? "BtnAccent" : "BtnDefault");
            btnReleasePage.Click += (s, e) => OpenUrlSafe(res.HtmlUrl, log);
            footer.Children.Add(btnReleasePage);

            Button btnClose = new Button
            {
                Content = LocalizationHelper.Get("Btn_Close", "✕ Close"),
                Height = 30,
                Padding = new Thickness(14, 0, 14, 0),
                IsCancel = true,
                Cursor = Cursors.Hand
            };
            btnClose.SetResourceReference(Button.StyleProperty, "BtnDefault");
            btnClose.Click += (s, e) => win.Close();
            footer.Children.Add(btnClose);

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            FluentIcons.UpgradeVisualTree(root);
            ModernChromeHelper.ApplyChrome(win, root, win.Title, true);
            win.ShowDialog();
        }

        private static void OpenUrlSafe(string url, Action<string> log)
        {
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                if (log != null) log("[UPDATE] Opening URL: " + url);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                OptiDialog.Show(string.Format(LocalizationHelper.Get("Msg_LinkOpenError", "Unable to open link: {0}"), ex.Message), "OptiAssist", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
