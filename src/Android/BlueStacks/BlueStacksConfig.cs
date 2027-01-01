using System.Globalization;
using System.Security;
using Anata.Config;
using Anata.Core;
using Microsoft.Win32;

namespace Anata.Android;

internal sealed class BlueStacksConfig(Logger logger, AppConfig config)
{
    private const string FileName = "bluestacks.conf";

    private const string RegistryKeyPath = @"SOFTWARE\BlueStacks_nxt";

    private const string RegistryValueName = "UserDefinedDir";

    private static readonly Lock ConfigFileLock = new();

    public bool CheckConfiguration()
    {
        if (!TryGetConfigTarget(out var path, out var entries))
        {
            logger.Warn("BlueStacks config check skipped: EmulatorInstance is blank");
            return false;
        }

        try
        {
            // Verify only required display/ADB entries here; optional performance and
            // bst.feature.* entries can be reset by BlueStacks on startup, so checking
            // them in BlueStacksResolution.CheckScreenAsync would cause reboot loops.
            if (HasRequiredEntries(File.ReadLines(path), entries, out var mismatch))
            {
                return true;
            }

            logger.Warn($"BlueStacks config out of sync: {mismatch}");
            logger.Debug($"path='{path}' instance='{config.EmulatorInstance}'");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warn("Could not read BlueStacks config; treating as out of sync");
            logger.Debug($"path='{path}' err='{ex.GetType().Name}: {ex.Message}'");
            return false;
        }
    }

    public bool SetConfiguration() => ApplyConfiguration(warnIfIncomplete: false);

    public bool EnsureConfiguration() => ApplyConfiguration(warnIfIncomplete: true);

    private bool ApplyConfiguration(bool warnIfIncomplete)
    {
        if (!TryGetConfigTarget(out var path, out var requiredEntries))
        {
            logger.Warn("EmulatorInstance is blank; skipping BlueStacks config update");
            return false;
        }

        lock (ConfigFileLock)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.Error($"Failed to read BlueStacks config '{path}'", ex);
                return false;
            }

            if (warnIfIncomplete && !HasRequiredEntries(lines, requiredEntries, out var mismatch))
            {
                logger.Warn($"BlueStacks config out of sync: {mismatch}");
                logger.Debug(
                    $"path='{path}' instance='{config.EmulatorInstance}' action='rewriting required and performance entries'"
                );
            }

            // Always apply best-effort performance/debloat entries alongside required ones
            // without logging a mismatch warning when only optional entries differ.
            (string Key, string QuotedValue)[] targetEntries =
            [
                .. requiredEntries,
                .. PerformanceEntries(),
            ];
            return ApplyEntries(path, lines, targetEntries);
        }
    }

    private bool TryGetConfigTarget(out string path, out (string Key, string QuotedValue)[] entries)
    {
        if (string.IsNullOrWhiteSpace(config.EmulatorInstance))
        {
            path = string.Empty;
            entries = [];
            return false;
        }

        path = ResolveConfigPath();
        entries = RequiredEntries();
        return true;
    }

    private static bool HasRequiredEntries(
        IEnumerable<string> lines,
        (string Key, string QuotedValue)[] entries,
        out string? mismatch
    )
    {
        Span<bool> seen = stackalloc bool[entries.Length];
        var matchedCount = 0;

        foreach (var line in lines)
        {
            if (!TrySplitEntry(line, out var key, out var value))
            {
                continue;
            }

            var entryIndex = FindEntryIndex(entries, key);
            if (entryIndex < 0 || seen[entryIndex])
            {
                continue;
            }

            // The first occurrence wins.
            seen[entryIndex] = true;
            var trimmedValue = value.Trim();
            if (
                !trimmedValue.Equals(
                    entries[entryIndex].QuotedValue.AsSpan(),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                mismatch =
                    $"{entries[entryIndex].Key} is {trimmedValue}, expected {entries[entryIndex].QuotedValue}";
                return false;
            }

            matchedCount++;
            if (matchedCount == entries.Length)
            {
                mismatch = null;
                return true;
            }
        }

        for (var i = 0; i < entries.Length; i++)
        {
            if (!seen[i])
            {
                mismatch = $"missing {entries[i].Key} (expected {entries[i].QuotedValue})";
                return false;
            }
        }

        mismatch = null;
        return true;
    }

    private bool ApplyEntries(
        string path,
        string[] lines,
        (string Key, string QuotedValue)[] entries
    )
    {
        var updatedCount = 0;
        var addedCount = 0;
        Span<bool> found = stackalloc bool[entries.Length];
        var foundCount = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!TrySplitEntry(lines[i], out var key, out _))
            {
                continue;
            }

            var entryIndex = FindEntryIndex(entries, key);
            if (entryIndex < 0)
            {
                continue;
            }

            var rendered = $"{entries[entryIndex].Key}={entries[entryIndex].QuotedValue}";
            if (!string.Equals(lines[i], rendered, StringComparison.Ordinal))
            {
                updatedCount++;
                lines[i] = rendered;
            }
            if (!found[entryIndex])
            {
                found[entryIndex] = true;
                foundCount++;
            }
        }

        IReadOnlyList<string> linesToWrite = lines;
        if (foundCount < entries.Length)
        {
            List<string> extendedLines = [.. lines];
            for (var j = 0; j < entries.Length; j++)
            {
                if (!found[j])
                {
                    addedCount++;
                    extendedLines.Add($"{entries[j].Key}={entries[j].QuotedValue}");
                }
            }
            linesToWrite = extendedLines;
        }

        if (updatedCount == 0 && addedCount == 0)
        {
            logger.Debug($"BlueStacks config unchanged entries={entries.Length} path='{path}'");
            return true;
        }

        try
        {
            ConfigManager.WriteAllTextAtomic(
                path,
                string.Join(Environment.NewLine, linesToWrite) + Environment.NewLine
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Error($"Failed to write BlueStacks config '{path}'", ex);
            return false;
        }

        logger.Info($"Updated BlueStacks config for '{config.EmulatorInstance}'");
        logger.Debug($"path='{path}' updated={updatedCount} added={addedCount}");
        return true;
    }

    private static int FindEntryIndex(
        (string Key, string QuotedValue)[] entries,
        ReadOnlySpan<char> key
    )
    {
        for (var i = 0; i < entries.Length; i++)
        {
            if (key.Equals(entries[i].Key.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string ResolveConfigPath()
    {
        var directory = ReadUserDefinedDirectory();
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "BlueStacks_nxt"
            );
        }

        return Path.Combine(directory, FileName);
    }

    internal static string? ResolveAdbSerial(string? instance, out string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(instance))
        {
            failureReason = "EmulatorInstance is blank";
            return null;
        }

        var path = ResolveConfigPath();
        if (!File.Exists(path))
        {
            failureReason = $"BlueStacks config not found at '{path}'";
            return null;
        }

        var normalizedInstance = instance.Trim();
        var statusKey = $"bst.instance.{normalizedInstance}.status.adb_port";
        var configuredKey = $"bst.instance.{normalizedInstance}.adb_port";
        string? statusPortText = null;
        string? configuredPortText = null;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (!TrySplitEntry(line, out var lineKey, out var value))
                {
                    continue;
                }

                if (
                    statusPortText is null
                    && lineKey.Equals(statusKey.AsSpan(), StringComparison.OrdinalIgnoreCase)
                )
                {
                    statusPortText = value.Trim().Trim('"').ToString();
                }
                else if (
                    configuredPortText is null
                    && lineKey.Equals(configuredKey.AsSpan(), StringComparison.OrdinalIgnoreCase)
                )
                {
                    configuredPortText = value.Trim().Trim('"').ToString();
                }

                if (statusPortText is not null && configuredPortText is not null)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failureReason = $"could not read '{path}' ({ex.GetType().Name}: {ex.Message})";
            return null;
        }

        static bool TryParsePort(string? portText, out int port)
        {
            port = 0;
            return portText is not null
                && int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                && port is >= 1 and <= 65535;
        }

        // Prefer BlueStacks' live status.adb_port over the static adb_port because BlueStacks
        // switches the bound port dynamically when the configured port is occupied.
        if (TryParsePort(statusPortText, out var statusPort))
        {
            failureReason = null;
            return $"127.0.0.1:{statusPort}";
        }

        if (TryParsePort(configuredPortText, out var configuredPort))
        {
            failureReason = null;
            return $"127.0.0.1:{configuredPort}";
        }

        if (configuredPortText is not null)
        {
            failureReason =
                $"key '{configuredKey}' has invalid port '{configuredPortText}' in '{path}' (expected 1-65535)";
            return null;
        }

        if (statusPortText is not null)
        {
            failureReason =
                $"key '{statusKey}' has invalid port '{statusPortText}' in '{path}' (expected 1-65535)";
            return null;
        }

        failureReason = $"key '{configuredKey}' not found in '{path}'";
        return null;
    }

    private static bool TrySplitEntry(
        ReadOnlySpan<char> line,
        out ReadOnlySpan<char> key,
        out ReadOnlySpan<char> value
    )
    {
        var separator = line.IndexOf('=');
        if (separator <= 0)
        {
            key = default;
            value = default;
            return false;
        }

        key = line[..separator].Trim();
        if (key.IsEmpty)
        {
            value = default;
            return false;
        }

        value = line[(separator + 1)..];
        return true;
    }

    private static string? ReadUserDefinedDirectory()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryKeyPath);
            return key?.GetValue(RegistryValueName) as string;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private (string Key, string QuotedValue)[] RequiredEntries()
    {
        var instance = config.EmulatorInstance;
        var prefix = $"bst.instance.{instance}.";
        var width = AppConstants.ScreenWidth.ToString(CultureInfo.InvariantCulture);
        var height = AppConstants.ScreenHeight.ToString(CultureInfo.InvariantCulture);
        var dpi = AppConstants.DisplayDpi.ToString(CultureInfo.InvariantCulture);
        return
        [
            ($"{prefix}fb_width", $"\"{width}\""),
            ($"{prefix}fb_height", $"\"{height}\""),
            ($"{prefix}dpi", $"\"{dpi}\""),
            ($"{prefix}gl_win_height", $"\"{height}\""),
            ($"{prefix}display_name", $"\"BlueStacks5-{instance}\""),
            ($"{prefix}show_sidebar", "\"0\""),
            ($"{prefix}google_login_popup_shown", "\"0\""),
            ("bst.enable_adb_access", "\"1\""),
        ];
    }

    private (string Key, string QuotedValue)[] PerformanceEntries()
    {
        var instance = config.EmulatorInstance;
        var prefix = $"bst.instance.{instance}.";
        var displayFps = AppConstants.DisplayFps.ToString(CultureInfo.InvariantCulture);
        return
        [
            // Per-instance rendering, overlay, and ad-panel overhead.
            ($"{prefix}astc_decoding_mode", "\"disabled\""), // Disable ASTC decoding to avoid CPU software decompression.
            ($"{prefix}custom_resolution_selected", "\"1\""), // Matches custom 860x732 resolution across instances.
            ($"{prefix}enable_fps_display", "\"0\""), // Avoid drawing per-frame FPS counter overlay.
            ($"{prefix}enable_vsync", "\"0\""), // Disable VSync waits.
            ($"{prefix}enable_high_fps", "\"0\""), // Keep high-FPS mode off for concurrent runs.
            ($"{prefix}max_fps", $"\"{displayFps}\""), // Cut rendered frames vs 30 FPS while beating 250 ms polling.
            ($"{prefix}eco_mode_max_fps", "\"5\""), // Keep Eco Mode frame cap low when enabled.
            ($"{prefix}enable_notifications", "\"0\""), // Suppress instance notification overhead.
            ($"{prefix}autohide_notifications", "\"1\""), // Auto-hide notification banners if any appear so pixels stay unobstructed.
            ($"{prefix}enable_fullscreen_all_apps", "\"0\""), // Keep apps windowed at the fixed client size instead of entering fullscreen.
            ($"{prefix}enable_logcat_redirection", "\"0\""), // Avoid forwarding guest logcat to host.
            ($"{prefix}android_sound_while_tapping", "\"0\""), // Disable tap sound synthesis.
            ($"{prefix}game_controls_enabled", "\"0\""), // Injects input via ADB/minitouch, not keymaps.
            ($"{prefix}pin_to_top", "\"0\""), // Keep instances from pinning topmost and competing for window Z-order.
            ($"{prefix}ads_screen_width", "\"0\""), // Collapse ad panel width.
            ($"{prefix}ads_screen_width_percentage", "\"0\""), // Collapse ad panel share.
            ($"{prefix}split_ad_enabled", "\"0\""), // Disable split-screen ads.
            ($"{prefix}split_ad_show_times", "\"-1\""), // Disable split-ad scheduling.
            ($"{prefix}show_nowbux_rewards_red_dot_onboarding", "\"0\""), // Hide nowBux onboarding badge.
            // Global multi-instance resource, input, and overlay defaults.
            ("bst.qt_renderer", "\"Software\""), // Use software rendering for the BlueStacks UI chrome.
            ("bst.fixed_window_size", "\"1\""), // Prevent accidental resizes from breaking coordinates.
            ("bst.enable_mem_dedup", "\"1\""), // Enable memory deduplication to share identical guest pages across instances.
            ("bst.mem_swap_enabled", "\"0\""), // Avoid swapping guest RAM to disk.
            ("bst.mute_all_instances", "\"1\""), // Mute audio output/mixing across all instances.
            ("bst.usage_stats_interval", "\"0\""), // Disable periodic usage-stats uploads.
            ("bst.mim.max_fps", $"\"{displayFps}\""), // Match Multi-Instance Manager default FPS to max_fps.
            ("bst.custom_cursor_enabled", "\"0\""), // Disable custom cursor rendering (Anata uses ADB/minitouch, not mouse cursor).
            ("bst.enable_adb_remote_access", "\"0\""), // Keep ADB bound locally (ResolveAdbSerial only uses 127.0.0.1).
            ("bst.enable_gamepad_detection", "\"0\""), // Avoid polling/detecting host gamepads across instances.
            ("bst.enable_gamepad_vibration", "\"0\""), // Disable gamepad vibration handling.
            ("bst.enable_navigationbar", "\"0\""), // Keep the Android navigation bar hidden so layout/coordinates stay consistent.
            ("bst.key_controls_overlay_enabled", "\"0\""), // Keep on-screen keymapping overlay rendering disabled.
            ("bst.create_desktop_shortcuts", "\"0\""), // Prevent creating desktop shortcuts for apps across instances.
            ("bst.show_camera_detection_message", "\"0\""), // Suppress camera detection popups during unattended runs.
            ("bst.show_gamepad_detection_message", "\"0\""), // Suppress gamepad detection popups alongside disabled gamepad detection.
            ("bst.show_charger_warning", "\"0\""), // Suppress charger warning popups during unattended runs.
            // Global ads, cloud uploads, promos, unused features, and telemetry.
            ("bst.enable_programmatic_ads", "\"0\""), // Master switch to disable programmatic ads.
            ("bst.enable_android_ads_test_app", "\"0\""), // Disable Android in-app ad test app.
            ("bst.enable_auto_upload_recording", "\"0\""), // Disable automatic upload of recordings.
            ("bst.enable_boot_banner", "\"0\""), // Disable promotional boot banner.
            ("bst.enable_bsx_app_shortcuts", "\"0\""), // Disable BlueStacks X app shortcuts.
            ("bst.enable_discord_integration", "\"0\""), // Disable Discord integration.
            ("bst.enable_sigin_gamelaunch", "\"0\""), // Disable sign-in prompt on game launch.
            ("bst.enable_webengine_console_log", "\"0\""), // Disable embedded WebEngine console logging.
            ("bst.launch_store_on_boot", "\"0\""), // Avoid launching the BlueStacks Store on boot.
            ("bst.feature.ai_chat", "\"0\""), // Disable AI chat feature.
            ("bst.feature.android_ads_stats", "\"0\""), // Disable Android ads telemetry.
            ("bst.feature.app_install_stats", "\"0\""), // Disable app install telemetry.
            ("bst.feature.auto_upload_nowgg_moments", "\"0\""), // Disable automatic upload of Moments clips to now.gg.
            ("bst.feature.auto_upload_nowgg_recording", "\"0\""), // Disable automatic upload of recordings to now.gg.
            ("bst.feature.bluestacksX", "\"0\""), // Disable BlueStacks X integration.
            ("bst.feature.creator_studio", "\"0\""), // Disable Creator Studio feature.
            ("bst.feature.live_stream", "\"0\""), // Disable live-streaming feature.
            ("bst.feature.macros", "\"0\""), // Disable BlueStacks macro subsystem (Anata automates via ADB/minitouch).
            ("bst.feature.nowbux", "\"0\""), // Disable nowBux rewards/ad system.
            ("bst.feature.nowgg_cloud_upload_enabled", "\"0\""), // Disable now.gg cloud uploads.
            ("bst.feature.nowgg_login_popup", "\"0\""), // Disable now.gg login/ad popup.
            ("bst.feature.popout_ai_chat", "\"0\""), // Disable pop-out AI chat feature.
            ("bst.feature.programmatic_ads", "\"0\""), // Disable programmatic ads feature flag.
            ("bst.feature.quicklaunch", "\"0\""), // Disable QuickLaunch feature.
            ("bst.feature.send_internal_notification_stats", "\"0\""), // Disable internal notification telemetry.
            ("bst.feature.send_notification_stats", "\"0\""), // Disable notification telemetry.
            ("bst.feature.send_nowbux_login_boot_stats", "\"0\""), // Disable nowBux login/boot telemetry.
            ("bst.feature.send_offer_stats", "\"0\""), // Disable offer/ad telemetry.
            ("bst.feature.send_programmatic_ads_boot_stats", "\"0\""), // Disable programmatic-ad boot telemetry.
            ("bst.feature.send_programmatic_ads_click_stats", "\"0\""), // Disable programmatic-ad click telemetry.
            ("bst.feature.send_programmatic_ads_fill_stats", "\"0\""), // Disable programmatic-ad fill telemetry.
            ("bst.feature.show_boot_banner_preference", "\"0\""), // Hide boot banner preference UI.
            ("bst.feature.show_cloud_instance", "\"0\""), // Hide BlueStacks X cloud instance entry.
            ("bst.feature.show_gp_ads", "\"0\""), // Disable Google Play ads.
            ("bst.feature.show_guest_signin", "\"0\""), // Disable guest sign-in prompt UI.
            ("bst.feature.show_moments", "\"0\""), // Disable Moments 30-second gameplay clip capture/UI.
            ("bst.feature.show_programmatic_ads_preference", "\"0\""), // Hide programmatic ads preference UI.
            ("bst.feature.show_quest_icon", "\"0\""), // Disable Quest icon promo UI.
            ("bst.feature.show_sdk_gp_popup", "\"0\""), // Disable Google Play SDK popup UI.
            ("bst.feature.side_panel", "\"0\""), // Disable the global side panel feature flag.
            ("bst.feature.skipNowggLogin", "\"1\""), // Skip now.gg login flow.
            ("bst.feature.usage_stats", "\"0\""), // Disable usage statistics telemetry.
        ];
    }
}
