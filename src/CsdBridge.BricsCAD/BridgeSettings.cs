using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsdBridge.Core.Agent;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// Per-user settings in %APPDATA%\CsdBridge\settings.json, and the API key stored
    /// encrypted for the current Windows user (DPAPI) in %APPDATA%\CsdBridge\apikey.bin.
    /// </summary>
    internal sealed class BridgeSettings
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CsdBridge.ApiKey.v1");

        public static string Folder { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CsdBridge");

        public static string SettingsPath => Path.Combine(Folder, "settings.json");

        private static string KeyPath => Path.Combine(Folder, "apikey.bin");

        /// <summary>The user's own routines.</summary>
        public static string PersonalRoutinesFolder => Path.Combine(Folder, "routines");

        public static string LogFolder { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CsdBridge", "logs");

        /// <summary>claude-opus-5-5 (default), claude-sonnet-5-5 or claude-haiku-5-5. The chat panel and AIMODEL set it.</summary>
        [JsonPropertyName("model")]
        public string Model { get; set; } = ModelCatalog.Opus;

        /// <summary>Effort level for Normal requests: low | medium | high | xhigh | max.</summary>
        [JsonPropertyName("effort")]
        public string Effort { get; set; } = "high";

        /// <summary>auto | quick | normal | thorough. Auto picks per request.</summary>
        [JsonPropertyName("effort_mode")]
        public string EffortModeName { get; set; } = "auto";

        /// <summary>Effort level for Quick requests (simple edits and questions).</summary>
        [JsonPropertyName("effort_quick")]
        public string EffortQuick { get; set; } = "low";

        /// <summary>Effort level for Thorough requests (big, multi-step jobs).</summary>
        [JsonPropertyName("effort_thorough")]
        public string EffortThorough { get; set; } = "xhigh";

        [JsonPropertyName("max_turns")]
        public int MaxTurns { get; set; } = 30;

        [JsonPropertyName("server_side_fallback")]
        public bool ServerSideFallback { get; set; } = true;

        /// <summary>
        /// Office standards file. Point this at a network share so the whole office uses
        /// one file. Empty means office-standards.md next to the add-in DLL.
        /// </summary>
        /// <summary>Prompt cache lifetime: "1h" (default, best for sessions with pauses) or "5m".</summary>
        [JsonPropertyName("cache_ttl")]
        public string CacheTtl { get; set; } = "1h";

        /// <summary>Drop old tool results once a conversation passes this many input tokens (0 = never).</summary>
        [JsonPropertyName("clear_old_tool_results_after_tokens")]
        public int ClearToolResultsAfterTokens { get; set; } = 60000;

        /// <summary>Civil Site Design tools: "off", "read" (look but don't change; default) or "edit".</summary>
        [JsonPropertyName("csd_mode")]
        public string CsdMode { get; set; } = "read";

        /// <summary>Road drafting conventions file. Empty means road-drafting.json next to the add-in DLL.</summary>
        [JsonPropertyName("road_drafting_file")]
        public string? RoadDraftingFile { get; set; }

        /// <summary>
        /// The office's scale bar settings for AISCALEBARS: the block for each scale, combined
        /// blocks, and where bars go. Point this at a network share so the whole office uses one
        /// file. Empty means this user's own scale-bars.json if AISCALEBARSETUP has saved one,
        /// else the scale-bars.json next to the add-in DLL.
        /// </summary>
        [JsonPropertyName("scale_bar_file")]
        public string? ScaleBarFile { get; set; }

        /// <summary>
        /// The older way to set scale bars up, still honoured: when this is set it is used
        /// instead of the scale bar file. Remove it to use the file.
        /// </summary>
        [JsonPropertyName("scale_bars")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CsdBridge.Core.Drawing.ScaleBarSettings? ScaleBars { get; set; }

        /// <summary>Long section pipe hatch settings (AIPIPEHATCH). Empty means long-section-hatch.json next to the add-in DLL.</summary>
        [JsonPropertyName("long_section_hatch_file")]
        public string? LongSectionHatchFile { get; set; }

        /// <summary>
        /// The layers on the layer wheel (AILAYERWHEEL). Point this at a network share so the whole
        /// office uses one file. Empty means this user's own layer-wheel.json if AILAYERWHEELSETUP
        /// has saved one, else the layer-wheel.json next to the add-in DLL.
        /// </summary>
        [JsonPropertyName("layer_wheel_file")]
        public string? LayerWheelFile { get; set; }

        /// <summary>
        /// The office title block set-up for the sheet register (AISHEETS): attribute tags,
        /// revision codes, sheet index. Point this at a network share so the whole office uses
        /// one file. Empty means the sheet-register.json next to the add-in DLL.
        /// </summary>
        [JsonPropertyName("sheet_register_file")]
        public string? SheetRegisterFile { get; set; }

        /// <summary>
        /// The commands on the command wheel (AICMDWHEEL). Point this at a network share so the
        /// whole office uses one file. Empty means this user's own command-wheel.json if
        /// AICMDWHEELSETUP has saved one, else the command-wheel.json next to the add-in DLL.
        /// </summary>
        [JsonPropertyName("command_wheel_file")]
        public string? CommandWheelFile { get; set; }

        /// <summary>
        /// The Before You Dig checklist settings (AIBYDA): the asset owners expected at every site
        /// and how long plans stay current. Point this at a network share so the whole office uses
        /// one file. Empty means byda-authorities.json next to the add-in DLL.
        /// </summary>
        [JsonPropertyName("byda_authorities_file")]
        public string? BydaAuthoritiesFile { get; set; }

        /// <summary>Parking space numbering (AIPARKNUM), set in AIPARKSETUP. Empty until first set up.</summary>
        [JsonPropertyName("parking_numbers")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CsdBridge.Core.Drawing.ParkingNumberSettings? ParkingNumbers { get; set; }

        [JsonPropertyName("standards_file")]
        public string? StandardsFile { get; set; }

        /// <summary>
        /// The office's shared routines folder, e.g. on a network drive, listed next to each
        /// user's own routines. Empty means none.
        /// </summary>
        [JsonPropertyName("office_routines_folder")]
        public string? OfficeRoutinesFolder { get; set; }

        /// <summary>Optional API base URL, e.g. an internal gateway that holds the key.</summary>
        [JsonPropertyName("base_url")]
        public string? BaseUrl { get; set; }

        public static BridgeSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    return JsonSerializer.Deserialize<BridgeSettings>(File.ReadAllText(SettingsPath)) ?? new BridgeSettings();
                }
            }
            catch (Exception ex)
            {
                // Defaults for this session, but never write them over the user's file: a typo would wipe every setting.
                return new BridgeSettings { LoadProblem = ex.Message };
            }

            var defaults = new BridgeSettings();
            defaults.Save(); // write a template the user can edit
            return defaults;
        }

        /// <summary>Why settings.json couldn't be read, or null. Such settings are defaults and are never saved.</summary>
        [JsonIgnore]
        public string? LoadProblem { get; private set; }

        public void Save()
        {
            if (LoadProblem != null)
            {
                throw new InvalidOperationException($"{SettingsPath} couldn't be read ({LoadProblem}), so it was not overwritten.");
            }

            Directory.CreateDirectory(Folder);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }

        public EffortLevels EffortLevels() => new EffortLevels
        {
            Quick = DraftingAgent.NormalizeEffort(EffortQuick),
            Normal = DraftingAgent.NormalizeEffort(Effort),
            Thorough = DraftingAgent.NormalizeEffort(EffortThorough),
        };

        public AgentOptions ToAgentOptions() => new AgentOptions
        {
            Model = Model,
            Effort = Effort,
            MaxTurns = MaxTurns,
            ServerSideFallback = ServerSideFallback,
            HostName = "BricsCAD",
            LongCache = !string.Equals(CacheTtl, "5m", StringComparison.OrdinalIgnoreCase),
            ClearToolResultsAfterTokens = Math.Max(0, ClearToolResultsAfterTokens),
            OfficeStandards = LoadStandards(),
        };

        public string ResolvedStandardsPath()
        {
            if (!string.IsNullOrWhiteSpace(StandardsFile))
            {
                return Environment.ExpandEnvironmentVariables(StandardsFile!);
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "office-standards.md");
        }

        /// <summary>The office routines folder with environment variables expanded, or null when none is set.</summary>
        public string? ResolvedOfficeRoutinesFolder() =>
            string.IsNullOrWhiteSpace(OfficeRoutinesFolder) ? null : Environment.ExpandEnvironmentVariables(OfficeRoutinesFolder!.Trim());

        public string ResolvedRoadDraftingPath()
        {
            if (!string.IsNullOrWhiteSpace(RoadDraftingFile))
            {
                return Environment.ExpandEnvironmentVariables(RoadDraftingFile!);
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "road-drafting.json");
        }

        /// <summary>The road drafting conventions, or null with the reason.</summary>
        public CsdBridge.Core.Civil.RoadConventions? LoadRoadConventions(out string? error)
        {
            string path = ResolvedRoadDraftingPath();
            error = null;
            try
            {
                if (!File.Exists(path))
                {
                    error = $"{path} not found";
                    return null;
                }

                return CsdBridge.Core.Civil.RoadConventions.Load(path);
            }
            catch (Exception ex)
            {
                error = $"{path}: {ex.Message}";
                return null;
            }
        }

        public string ResolvedLongSectionHatchPath()
        {
            if (!string.IsNullOrWhiteSpace(LongSectionHatchFile))
            {
                return Environment.ExpandEnvironmentVariables(LongSectionHatchFile!);
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "long-section-hatch.json");
        }

        /// <summary>The AIPIPEHATCH settings; the built-in defaults, with the reason, if the file can't be read.</summary>
        public CsdBridge.Core.Civil.LongSectionHatchSettings LoadLongSectionHatch(out string? note)
        {
            string path = ResolvedLongSectionHatchPath();
            note = null;
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Civil.LongSectionHatchSettings.Load(path);
                }

                note = $"{path} not found";
            }
            catch (Exception ex)
            {
                note = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Civil.LongSectionHatchSettings();
        }

        public string ResolvedBydaAuthoritiesPath()
        {
            if (!string.IsNullOrWhiteSpace(BydaAuthoritiesFile))
            {
                return Environment.ExpandEnvironmentVariables(BydaAuthoritiesFile!);
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "byda-authorities.json");
        }

        /// <summary>The AIBYDA settings; an empty list of expected owners, with the reason, if the file can't be read.</summary>
        public CsdBridge.Core.Byda.BydaSettings LoadByda(out string? note)
        {
            string path = ResolvedBydaAuthoritiesPath();
            note = null;
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Byda.BydaSettings.Load(path);
                }

                note = $"{path} not found";
            }
            catch (Exception ex)
            {
                note = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Byda.BydaSettings();
        }

        /// <summary>This user's own scale bar file, used when no shared one is set.</summary>
        public static string PersonalScaleBarPath => Path.Combine(Folder, "scale-bars.json");

        /// <summary>Where AISCALEBARSETUP saves: the shared file if one is set, else this user's own.</summary>
        public string ScaleBarSavePath() =>
            string.IsNullOrWhiteSpace(ScaleBarFile)
                ? PersonalScaleBarPath
                : Environment.ExpandEnvironmentVariables(ScaleBarFile!.Trim());

        /// <summary>
        /// Where AISCALEBARS reads its settings: the shared file if one is set, else this user's
        /// own if there is one, else the office default installed next to the add-in DLL.
        /// </summary>
        public string ResolvedScaleBarPath()
        {
            string path = ScaleBarSavePath();
            if (!string.IsNullOrWhiteSpace(ScaleBarFile) || File.Exists(path))
            {
                return path;
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "scale-bars.json");
        }

        /// <summary>
        /// The scale bar settings. A file that isn't there gives the built-in defaults; one that
        /// can't be read gives <paramref name="problem"/>. <paramref name="path"/> is where they
        /// came from.
        /// </summary>
        public CsdBridge.Core.Drawing.ScaleBarSettings LoadScaleBars(out string path, out string? problem)
        {
            problem = null;
            if (ScaleBars != null)
            {
                path = SettingsPath + " (scale_bars)";
                return ScaleBars;
            }

            path = ResolvedScaleBarPath();
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Drawing.ScaleBarSettings.Load(path);
                }
            }
            catch (Exception ex)
            {
                problem = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Drawing.ScaleBarSettings();
        }

        /// <summary>This user's own command wheel file, used when no shared one is set.</summary>
        public static string PersonalCommandWheelPath => Path.Combine(Folder, "command-wheel.json");

        /// <summary>Where AICMDWHEELSETUP saves: the shared file if one is set, else this user's own.</summary>
        public string CommandWheelSavePath() =>
            string.IsNullOrWhiteSpace(CommandWheelFile)
                ? PersonalCommandWheelPath
                : Environment.ExpandEnvironmentVariables(CommandWheelFile!.Trim());

        /// <summary>
        /// Where AICMDWHEEL reads its commands: the shared file if one is set, else this user's
        /// own if there is one, else the office default installed next to the add-in DLL.
        /// </summary>
        public string ResolvedCommandWheelPath()
        {
            string path = CommandWheelSavePath();
            if (!string.IsNullOrWhiteSpace(CommandWheelFile) || File.Exists(path))
            {
                return path;
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "command-wheel.json");
        }

        /// <summary>
        /// The command wheel's commands. A file that isn't there gives an empty wheel; one that
        /// can't be read gives <paramref name="problem"/>.
        /// </summary>
        public CsdBridge.Core.Layers.CommandWheelSettings LoadCommandWheel(out string path, out string? problem)
        {
            path = ResolvedCommandWheelPath();
            problem = null;
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Layers.CommandWheelSettings.Load(path);
                }
            }
            catch (Exception ex)
            {
                problem = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Layers.CommandWheelSettings();
        }

        /// <summary>This user's own layer wheel file, used when no shared one is set.</summary>
        public static string PersonalLayerWheelPath => Path.Combine(Folder, "layer-wheel.json");

        /// <summary>Where AILAYERWHEELSETUP saves: the shared file if one is set, else this user's own.</summary>
        public string LayerWheelSavePath() =>
            string.IsNullOrWhiteSpace(LayerWheelFile)
                ? PersonalLayerWheelPath
                : Environment.ExpandEnvironmentVariables(LayerWheelFile!.Trim());

        /// <summary>
        /// Where AILAYERWHEEL reads its layers: the shared file if one is set, else this user's
        /// own if there is one, else the office default installed next to the add-in DLL.
        /// </summary>
        public string ResolvedLayerWheelPath()
        {
            string path = LayerWheelSavePath();
            if (!string.IsNullOrWhiteSpace(LayerWheelFile) || File.Exists(path))
            {
                return path;
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "layer-wheel.json");
        }

        /// <summary>
        /// The layer wheel's layers and options. A file that isn't there yet gives an empty wheel;
        /// one that can't be read gives <paramref name="problem"/>.
        /// </summary>
        public CsdBridge.Core.Layers.LayerWheelSettings LoadLayerWheel(out string path, out string? problem)
        {
            path = ResolvedLayerWheelPath();
            problem = null;
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Layers.LayerWheelSettings.Load(path);
                }
            }
            catch (Exception ex)
            {
                problem = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Layers.LayerWheelSettings();
        }

        /// <summary>Where the sheet register settings come from: the shared file if set, else the one next to the add-in DLL.</summary>
        public string ResolvedSheetRegisterPath()
        {
            if (!string.IsNullOrWhiteSpace(SheetRegisterFile))
            {
                return Environment.ExpandEnvironmentVariables(SheetRegisterFile!.Trim());
            }

            string dir = Path.GetDirectoryName(typeof(BridgeSettings).Assembly.Location) ?? ".";
            return Path.Combine(dir, "sheet-register.json");
        }

        /// <summary>
        /// The sheet register settings. A file that isn't there gives the built-in defaults (which
        /// match the office title block); one that can't be read gives <paramref name="problem"/>.
        /// </summary>
        public CsdBridge.Core.Sheets.SheetRegisterSettings LoadSheetRegister(out string path, out string? problem)
        {
            path = ResolvedSheetRegisterPath();
            problem = null;
            try
            {
                if (File.Exists(path))
                {
                    return CsdBridge.Core.Sheets.SheetRegisterSettings.Load(path);
                }
            }
            catch (Exception ex)
            {
                problem = $"{path}: {ex.Message}";
            }

            return new CsdBridge.Core.Sheets.SheetRegisterSettings();
        }

        private string? LoadStandards()
        {
            string path = ResolvedStandardsPath();
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        // ------------------------------------------------------------- API key

        /// <summary>The stored key, else ANTHROPIC_API_KEY. Null if neither is set.</summary>
        public static string? GetApiKey(out string source)
        {
            try
            {
                if (File.Exists(KeyPath))
                {
                    byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), Entropy, DataProtectionScope.CurrentUser);
                    source = "stored key (AIKEY)";
                    return Encoding.UTF8.GetString(plain);
                }
            }
            catch (CryptographicException)
            {
                // Stored by another Windows user or corrupted; ignore.
            }

            string? env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            source = string.IsNullOrEmpty(env) ? "none" : "ANTHROPIC_API_KEY environment variable";
            return string.IsNullOrEmpty(env) ? null : env;
        }

        public static void SetApiKey(string? key)
        {
            Directory.CreateDirectory(Folder);
            if (string.IsNullOrWhiteSpace(key))
            {
                if (File.Exists(KeyPath))
                {
                    File.Delete(KeyPath);
                }

                return;
            }

            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(key!.Trim()), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(KeyPath, cipher);
        }
    }
}
