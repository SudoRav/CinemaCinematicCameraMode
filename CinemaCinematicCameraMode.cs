using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace CinemaCinematicCameraMode
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [DefaultExecutionOrder(32000)]
    public sealed class CinemaCinematicCameraModePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.cccm.nuclearoption";
        public const string PluginName = "CinemaCinematicCameraMode";
        public const string PluginVersion = "0.8.17";
        internal static ConfigEntry<int> RecentShotExclusionCount;
        internal static ConfigEntry<float> ReturnToStandardDuration;
        internal static ConfigEntry<float> MinimumCameraDistanceMultiplier;
        internal static ConfigEntry<float> CompositionVariation;
        internal static ConfigEntry<bool> DisableDopplerDuringShots;
        internal static readonly Dictionary<CinematicShot, ConfigEntry<bool>>
        ShotEnabledEntries = new Dictionary<CinematicShot, ConfigEntry<bool>>();
        internal static readonly Dictionary<CinematicShot, ConfigEntry<string>>
        ShotFovRangeEntries = new Dictionary<CinematicShot, ConfigEntry<string>>();
        internal static readonly Dictionary<CinematicShot, ConfigEntry<string>>
        ShotZoomRangeEntries = new Dictionary<CinematicShot, ConfigEntry<string>>();
        internal static readonly Dictionary<CinematicShot, ConfigEntry<string>>
        ShotRollRangeEntries = new Dictionary<CinematicShot, ConfigEntry<string>>();
        internal static readonly Dictionary<CinematicShot, ConfigEntry<string>>
        ShotSkipRangeEntries = new Dictionary<CinematicShot, ConfigEntry<string>>();
        internal static ManualLogSource ModLog;
        private static CinematicShot[] ShotSettingsOrder;
        private static Vector2 ShotSettingsScrollPosition;
        private Harmony _harmony;
        private void Awake()
        {
            ModLog = Logger;
            RecentShotExclusionCount = Config.Bind(
                "Cinematic camera",
                "Recent shot exclusion count",
                4,
                new ConfigDescription(
                    "How many most recently selected shots are excluded from the next draw. " +
                    "Formation Shot is available only when a nearby friendly aircraft exists. " +
                    "0 = repeats are unrestricted.",
                    new AcceptableValueRange<int>(0, ShotDirector.TotalShotCount)));
            ReturnToStandardDuration = Config.Bind(
                "Cinematic camera",
                "Return to standard camera duration",
                1f,
                new ConfigDescription(
                    "Blend from the cinematic camera pose back to the standard camera when " +
                    "the aircraft is lost or cinematic camera control ends. 0 = instant, " +
                    "2 = two seconds.",
                    new AcceptableValueRange<float>(0f, 2f)));
            MinimumCameraDistanceMultiplier = Config.Bind(
                "Cinematic camera",
                "Minimum camera distance multiplier",
                1f,
                new ConfigDescription(
                    "Scales the minimum allowed distance between the cinematic camera and the aircraft. " +
                    "1.0 = current default, 0.5 = half the clearance (closer camera), 2.0 = double. " +
                    "A small 0.5 m safety floor remains to avoid placing the camera exactly at the target centre.",
                    new AcceptableValueRange<float>(0.1f, 2f)));
            CompositionVariation = Config.Bind(
                "Cinematic camera",
                "Composition variation",
                0.7f,
                new ConfigDescription(
                    "Strength of per-play random composition changes. 0 = authored composition, 1 = full variation.",
                    new AcceptableValueRange<float>(0f, 1f)));
            DisableDopplerDuringShots = Config.Bind(
                "Cinematic camera",
                "Disable Doppler on followed aircraft",
                true,
                "The vanilla TV camera stands still, so the game keeps the Doppler effect switched on for the " +
                "followed aircraft in this mode. This mod flies the camera along with the aircraft (like the vanilla " +
                "Orbit and Chase cameras, which switch that Doppler off), so Doppler no longer describes anything " +
                "physical and any one-frame camera hiccup is heard as a short high or low pitch glitch. " +
                "When enabled, Doppler is turned off for every sound of the followed aircraft (engines and any " +
                "other looping source) while a cinematic shot is active and handed back to the game when the " +
                "TV camera is left.");
            BindShotControls();
            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(CinemaCinematicCameraModePlugin).Assembly);
            Logger.LogInfo("Cinema Cinematic Mode " + PluginVersion + " loaded. Available shot types: " +
                ShotDirector.TotalShotCount + ". Formation Shot is selected only when a nearby friendly aircraft is available.");
        }
        private void LateUpdate()
        {
            ShotDirector.ReassertFov();
            ShotDirector.UpdateCameraReturnTransitions();
        }
        private void OnDestroy()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
            ShotDirector.Clear();
            ReturnToStandardDuration = null;
            MinimumCameraDistanceMultiplier = null;
            ShotEnabledEntries.Clear();
            ShotFovRangeEntries.Clear();
            ShotZoomRangeEntries.Clear();
            ShotRollRangeEntries.Clear();
            ShotSkipRangeEntries.Clear();
            ShotSettingsOrder = null;
            ShotSettingsScrollPosition = Vector2.zero;
            DisableDopplerDuringShots = null;
        }
        private void BindShotControls()
        {
            ShotEnabledEntries.Clear();
            ShotFovRangeEntries.Clear();
            ShotZoomRangeEntries.Clear();
            ShotRollRangeEntries.Clear();
            ShotSkipRangeEntries.Clear();

            CinematicShot[] shots = ShotDirector.GetRandomPoolShots();
            ShotSettingsOrder = shots;
            for (int i = 0; i < shots.Length; i++)
            {
                CinematicShot shot = shots[i];
                int order = shots.Length - i;

                ConfigEntry<bool> enabled = Config.Bind(
                    "Animation settings",
                    shot.ToString(),
                    true,
                    new ConfigDescription(
                        "When enabled, this shot remains available for automatic selection. " +
                        "The Play button runs it manually even when automatic selection is disabled.",
                        null,
                        new ConfigurationManagerAttributes
                        {
                            Browsable = false,
                            Order = order
                        }));
                ShotEnabledEntries[shot] = enabled;

                ConfigEntry<string> fovRange = Config.Bind(
                    "Animation settings",
                    shot.ToString() + "_FOV",
                    "0.5;2",
                    new ConfigDescription(
                        "FOV multiplier range: min;max",
                        null,
                        new ConfigurationManagerAttributes
                        {
                            HideSettingName = true,
                            HideDefaultButton = true,
                            Browsable = false
                        }));
                UpdateLegacyRangeDefault(fovRange, "1;1", "0.5;2");
                ShotFovRangeEntries[shot] = fovRange;

                ConfigEntry<string> zoomRange = Config.Bind(
                    "Animation settings",
                    shot.ToString() + "_ZOOM",
                    "1;3",
                    new ConfigDescription(
                        "ZOOM multiplier range: min;max",
                        null,
                        new ConfigurationManagerAttributes
                        {
                            HideSettingName = true,
                            HideDefaultButton = true,
                            Browsable = false
                        }));
                UpdateLegacyRangeDefault(zoomRange, "1;1", "1;3");
                ShotZoomRangeEntries[shot] = zoomRange;

                ConfigEntry<string> rollRange = Config.Bind(
                    "Animation settings",
                    shot.ToString() + "_ROLL",
                    "1;2",
                    new ConfigDescription(
                        "ROLL multiplier range: min;max",
                        null,
                        new ConfigurationManagerAttributes
                        {
                            HideSettingName = true,
                            HideDefaultButton = true,
                            Browsable = false
                        }));
                UpdateLegacyRangeDefault(rollRange, "1;1", "1;2");
                ShotRollRangeEntries[shot] = rollRange;

                ConfigEntry<string> skipRange = Config.Bind(
                    "Animation settings",
                    shot.ToString() + "_SKIP",
                    "40;40",
                    new ConfigDescription(
                        "SKIP range: maxStartSkip;maxEndSkip, in percent of the shot's timeline. " +
                        "Each end skips a random amount between 0 and its maximum.",
                        null,
                        new ConfigurationManagerAttributes
                        {
                            HideSettingName = true,
                            HideDefaultButton = true,
                            Browsable = false
                        }));
                UpdateLegacyRangeDefault(skipRange, "0;0", "40;40");
                ShotSkipRangeEntries[shot] = skipRange;
            }

            ConfigEntry<string> globalFovRange = Config.Bind(
                "Animation settings",
                "Global FOV range",
                "0.5;2",
                new ConfigDescription(
                    "Template FOV multiplier range copied to all shots when Apply is pressed.",
                    null,
                    new ConfigurationManagerAttributes
                    {
                        CustomDrawer = DrawGlobalFovRangeControl,
                        HideSettingName = true,
                        HideDefaultButton = true,
                        Order = shots.Length + 4
                    }));
            UpdateLegacyRangeDefault(globalFovRange, "1;1", "0.5;2");

            ConfigEntry<string> globalZoomRange = Config.Bind(
                "Animation settings",
                "Global ZOOM range",
                "1;3",
                new ConfigDescription(
                    "Template ZOOM multiplier range copied to all shots when Apply is pressed.",
                    null,
                    new ConfigurationManagerAttributes
                    {
                        CustomDrawer = DrawGlobalZoomRangeControl,
                        HideSettingName = true,
                        HideDefaultButton = true,
                        Order = shots.Length + 3
                    }));
            UpdateLegacyRangeDefault(globalZoomRange, "1;1", "1;3");

            ConfigEntry<string> globalRollRange = Config.Bind(
                "Animation settings",
                "Global ROLL range",
                "1;2",
                new ConfigDescription(
                    "Template ROLL multiplier range copied to all shots when Apply is pressed.",
                    null,
                    new ConfigurationManagerAttributes
                    {
                        CustomDrawer = DrawGlobalRollRangeControl,
                        HideSettingName = true,
                        HideDefaultButton = true,
                        Order = shots.Length + 2
                    }));
            UpdateLegacyRangeDefault(globalRollRange, "1;1", "1;2");

            ConfigEntry<string> globalSkipRange = Config.Bind(
                "Animation settings",
                "Global SKIP range",
                "40;40",
                new ConfigDescription(
                    "Template SKIP range (maxStartSkip;maxEndSkip, percent) copied to all shots when Apply is pressed.",
                    null,
                    new ConfigurationManagerAttributes
                    {
                        CustomDrawer = DrawGlobalSkipRangeControl,
                        HideSettingName = true,
                        HideDefaultButton = true,
                        Order = shots.Length + 1
                    }));
            UpdateLegacyRangeDefault(globalSkipRange, "0;0", "40;40");

            Config.Bind(
                "Animation settings",
                "Show individual animation settings",
                false,
                new ConfigDescription(
                    "Show or hide the individual controls for every cinematic shot.",
                    null,
                    new ConfigurationManagerAttributes
                    {
                        CustomDrawer = DrawIndividualShotSettingsControl,
                        HideSettingName = true,
                        HideDefaultButton = true,
                        Order = shots.Length
                    }));
        }

        private static void DrawGlobalFovRangeControl(ConfigEntryBase entry)
        {
            DrawGlobalRangeControl(entry, "Global FOV:", ShotFovRangeEntries, "0.5;2");
        }

        private static void DrawGlobalZoomRangeControl(ConfigEntryBase entry)
        {
            DrawGlobalRangeControl(entry, "Global ZOOM:", ShotZoomRangeEntries, "1;3");
        }

        private static void DrawGlobalRollRangeControl(ConfigEntryBase entry)
        {
            DrawGlobalRangeControl(entry, "Global ROLL:", ShotRollRangeEntries, "1;2");
        }

        private static void DrawGlobalSkipRangeControl(ConfigEntryBase entry)
        {
            DrawGlobalRangeControl(entry, "Global SKIP:", ShotSkipRangeEntries, "40;40");
        }

        private static void DrawGlobalRangeControl(
            ConfigEntryBase entry,
            string label,
            Dictionary<CinematicShot, ConfigEntry<string>> targetEntries,
            string defaultValue)
        {
            if (entry == null || targetEntries == null)
                return;

            UnityEngine.GUILayout.Label(label, UnityEngine.GUILayout.Width(86f));
            string currentValue = entry.BoxedValue as string ?? defaultValue;
            string newValue = UnityEngine.GUILayout.TextField(
                currentValue, UnityEngine.GUILayout.Width(82f));
            if (newValue != currentValue)
                entry.BoxedValue = newValue;

            if (UnityEngine.GUILayout.Button("Apply to all", UnityEngine.GUILayout.Width(86f)))
            {
                // Read the just-edited value so clicking Apply in the same GUI frame
                // always copies what is currently visible in the global text box.
                string valueToApply = entry.BoxedValue as string ?? defaultValue;
                int appliedCount = 0;
                foreach (KeyValuePair<CinematicShot, ConfigEntry<string>> pair in targetEntries)
                {
                    if (pair.Value == null)
                        continue;
                    pair.Value.Value = valueToApply;
                    appliedCount++;
                }

                if (ModLog != null)
                    ModLog.LogInfo(label + " range applied to " + appliedCount + " shots: " + valueToApply);
            }
        }

        private static void UpdateLegacyRangeDefault(
            ConfigEntryBase entry, string oldDefault, string newDefault)
        {
            if (entry == null)
                return;

            string currentValue = entry.BoxedValue as string;
            if (string.Equals(currentValue == null ? null : currentValue.Trim(),
                    oldDefault, StringComparison.Ordinal))
                entry.BoxedValue = newDefault;
        }

        private static void DrawIndividualShotSettingsControl(ConfigEntryBase entry)
        {
            if (entry == null)
                return;

            UnityEngine.GUILayout.BeginVertical(UnityEngine.GUILayout.ExpandWidth(true));
            bool isExpanded = entry.BoxedValue is bool && (bool)entry.BoxedValue;
            if (UnityEngine.GUILayout.Button(
                    isExpanded ? "Hide individual animation settings" :
                        "Show individual animation settings",
                    UnityEngine.GUILayout.Width(260f)))
            {
                isExpanded = !isExpanded;
                entry.BoxedValue = isExpanded;
            }

            if (isExpanded && ShotSettingsOrder != null)
            {
                ShotSettingsScrollPosition = UnityEngine.GUILayout.BeginScrollView(
                    ShotSettingsScrollPosition, UnityEngine.GUILayout.Height(420f),
                    UnityEngine.GUILayout.ExpandWidth(true));
                for (int i = 0; i < ShotSettingsOrder.Length; i++)
                {
                    ConfigEntry<bool> shotEntry;
                    if (!ShotEnabledEntries.TryGetValue(ShotSettingsOrder[i], out shotEntry) ||
                            shotEntry == null)
                        continue;

                    UnityEngine.GUILayout.BeginHorizontal();
                    DrawShotControl(shotEntry);
                    UnityEngine.GUILayout.EndHorizontal();
                }
                UnityEngine.GUILayout.EndScrollView();
            }
            UnityEngine.GUILayout.EndVertical();
        }

        private static void DrawShotControl(ConfigEntryBase entry)
        {
            CinematicShot shot;
            if (entry == null || !Enum.TryParse(entry.Definition.Key, out shot))
                return;

            UnityEngine.GUILayout.Label(
                GetShotDisplayName(shot), UnityEngine.GUILayout.Width(155f));

            bool currentValue = entry.BoxedValue is bool && (bool)entry.BoxedValue;
            bool newValue = UnityEngine.GUILayout.Toggle(
                currentValue, string.Empty, UnityEngine.GUILayout.Width(25f));
            if (newValue != currentValue)
                entry.BoxedValue = newValue;

            if (UnityEngine.GUILayout.Button("Play", UnityEngine.GUILayout.Width(48f)))
                ShotDirector.RequestManualShot(shot);

            DrawInlineRange("FOV:", ShotFovRangeEntries, shot, 29f, "0.5;2");
            DrawInlineRange("ZOOM:", ShotZoomRangeEntries, shot, 43f, "1;3");
            DrawInlineRange("ROLL:", ShotRollRangeEntries, shot, 39f, "1;2");
            DrawInlineRange("SKIP:", ShotSkipRangeEntries, shot, 39f, "40;40");
        }

        private static void DrawInlineRange(
            string label,
            Dictionary<CinematicShot, ConfigEntry<string>> rangeEntries,
            CinematicShot shot,
            float labelWidth,
            string defaultValue)
        {
            ConfigEntry<string> rangeEntry;
            if (rangeEntries == null || !rangeEntries.TryGetValue(shot, out rangeEntry) ||
                    rangeEntry == null)
            {
                return;
            }

            UnityEngine.GUILayout.Label(label, UnityEngine.GUILayout.Width(labelWidth));
            string currentValue = rangeEntry.Value ?? defaultValue;
            string newValue = UnityEngine.GUILayout.TextField(
                currentValue, UnityEngine.GUILayout.Width(58f));
            if (newValue != currentValue)
                rangeEntry.Value = newValue;
        }

        private static string GetShotDisplayName(CinematicShot shot)
        {
            switch (shot)
            {
                case CinematicShot.SideTracking: return "Side tracking";
                case CinematicShot.RearChase: return "Rear chase";
                case CinematicShot.FrontQuarterTracking: return "Front-quarter tracking";
                case CinematicShot.OverheadTracking: return "Overhead tracking";
                case CinematicShot.FullOrbit: return "Full orbit";
                case CinematicShot.HalfOrbit: return "Half orbit";
                case CinematicShot.CorkscrewOrbit: return "Corkscrew orbit";
                case CinematicShot.HeadOnPass: return "Head-on pass";
                case CinematicShot.LowAltitudeFlyby: return "Low-altitude fly-by";
                case CinematicShot.LateralFlyby: return "Lateral fly-by";
                case CinematicShot.BankingFollow: return "Banking follow";

                case CinematicShot.DollyZoom: return "Dolly zoom";
                case CinematicShot.LowAngleReveal: return "Low-angle reveal";
                case CinematicShot.TelephotoTracking: return "Telephoto tracking";
                case CinematicShot.CockpitSide: return "Cockpit-side shot";
                case CinematicShot.EngineShot: return "Engine shot";
                case CinematicShot.WingShot: return "Wing shot";
                case CinematicShot.FormationShot: return "Formation shot";
                case CinematicShot.WideAngleHero: return "Wide-angle hero";
                case CinematicShot.RearUndersideHero: return "Rear underside hero";
                case CinematicShot.WideScenicTracking: return "Wide scenic tracking";
                case CinematicShot.FovReveal: return "Wide FOV reveal";
                case CinematicShot.AggressiveFrontQuarter: return "Aggressive front-quarter";
                case CinematicShot.CloseSidePortrait: return "Close side portrait";
                case CinematicShot.UndersidePortrait: return "Underside portrait";
                case CinematicShot.AfterburnerHero: return "Afterburner hero";
                case CinematicShot.UltraWidePerspective: return "Ultra-wide perspective";
                case CinematicShot.DiagonalOrbit: return "Diagonal orbit";
                case CinematicShot.HighToLowOrbit: return "High-to-low orbit";
                case CinematicShot.ReverseOrbit: return "Reverse orbit";
                case CinematicShot.ExtremeTelephoto: return "Extreme telephoto";
                case CinematicShot.WideToTele: return "Wide-to-tele";
                case CinematicShot.DutchOrbit: return "Dutch orbit";
                case CinematicShot.DelayedPan: return "Delayed pan";
                case CinematicShot.GroundBackdropPass: return "Ground backdrop pass";
                case CinematicShot.RearNozzleTelephoto: return "Rear nozzle telephoto";
                case CinematicShot.QuarterNozzleTelephoto: return "Quarter nozzle telephoto";
                case CinematicShot.CockpitFrontQuarter: return "Cockpit front-quarter";
                case CinematicShot.CockpitOverShoulder: return "Cockpit over-shoulder";
                case CinematicShot.WingtipLookBack: return "Wingtip look-back";
                case CinematicShot.TailQuarterPortrait: return "Tail-quarter portrait";
                case CinematicShot.FrontUndersideSweep: return "Front underside sweep";
                case CinematicShot.HighRearChase: return "High rear chase";
                case CinematicShot.LowFrontRise: return "Low front rise";
                case CinematicShot.SideTelephoto: return "Side telephoto";
                case CinematicShot.HeadOnTelephoto: return "Head-on telephoto";
                case CinematicShot.OverheadOrbit: return "Overhead orbit";
                case CinematicShot.UnderbellyOrbit: return "Underbelly orbit";
                case CinematicShot.CraneRise: return "Crane rise";
                case CinematicShot.FrontDollyIn: return "Front dolly-in";
                case CinematicShot.SidePullBack: return "Side pull-back";
                case CinematicShot.RearSweep: return "Rear sweep";
                case CinematicShot.NoseSweep: return "Nose sweep";
                case CinematicShot.SideGlide: return "Side glide";
                case CinematicShot.DutchRearChase: return "Dutch rear chase";
                case CinematicShot.DutchFrontLow: return "Dutch front-low";
                case CinematicShot.LowRearCenter: return "Low rear centre";
                case CinematicShot.HighFrontQuarter: return "High front-quarter";
                case CinematicShot.NozzleWideClose: return "Nozzle wide close-up";
                case CinematicShot.TeleOrbit: return "Telephoto orbit";
                default: return shot.ToString();
            }
        }
    }
    // OriginalTv is retained as the game's vanilla fallback and is not part of the mod shot pool.
    internal enum CinematicShot
    {
        OriginalTv = 0,
            SideTracking = 1,
            RearChase = 2,
            FrontQuarterTracking = 3,
            OverheadTracking = 4,
            FullOrbit = 5,
            HalfOrbit = 6,
            CorkscrewOrbit = 7,
            HeadOnPass = 8,
            LowAltitudeFlyby = 9,
            LateralFlyby = 10,
            BankingFollow = 11,
            DollyZoom = 12,
            LowAngleReveal = 13,
            TelephotoTracking = 14,
            CockpitSide = 15,
            EngineShot = 16,

            WingShot = 17,
            FormationShot = 18,
            WideAngleHero = 19,
            RearUndersideHero = 20,
            WideScenicTracking = 21,
            FovReveal = 22,
            AggressiveFrontQuarter = 23,
            CloseSidePortrait = 24,
            UndersidePortrait = 25,
            AfterburnerHero = 26,
            UltraWidePerspective = 27,
            DiagonalOrbit = 28,
            HighToLowOrbit = 29,
            ReverseOrbit = 30,
            ExtremeTelephoto = 31,
            WideToTele = 32,
            DutchOrbit = 33,
            DelayedPan = 34,
            GroundBackdropPass = 35,
            RearNozzleTelephoto = 36,
            QuarterNozzleTelephoto = 37,
            CockpitFrontQuarter = 38,
            CockpitOverShoulder = 39,
            WingtipLookBack = 40,
            TailQuarterPortrait = 41,
            FrontUndersideSweep = 42,
            HighRearChase = 43,
            LowFrontRise = 44,
            SideTelephoto = 45,
            HeadOnTelephoto = 46,
            OverheadOrbit = 47,
            UnderbellyOrbit = 48,
            CraneRise = 49,
            FrontDollyIn = 50,
            SidePullBack = 51,
            RearSweep = 52,
            NoseSweep = 53,
            SideGlide = 54,
            DutchRearChase = 55,
            DutchFrontLow = 56,
            LowRearCenter = 57,
            HighFrontQuarter = 58,
            NozzleWideClose = 59,
            TeleOrbit = 60
    }
    // A speed profile is selected once for each shot and remaps its normalized timeline.
    // The spatial trajectory remains authored by the shot; only the pace along it changes.
    internal enum CameraSpeedCurve
    {
        SmoothStep = 0,
        FastStart = 1,
        FastEnd = 2,
        Constant = 3
    }

    internal sealed class ShotRuntime
    {
        internal CinematicShot ActiveShot;
        internal bool HasActiveShot;
        internal float ShotElapsed;
        internal float ShotDuration;
        // Fractions of the shot timeline omitted at its beginning and end.
        internal float SkipStartFraction;
        internal float ShotEndElapsed;
        internal CameraSpeedCurve SpeedCurve;
        internal float SideSign = 1f;
        internal float OrbitStartAngle;
        internal float OrbitSweepDegrees;
        internal bool HasSmoothedHeading;
        internal Vector3 SmoothedHeading = Vector3.forward;
        // Smooth aircraft-relative camera motion, not world-space motion. This prevents
        // camera lag at high aircraft speeds while softening changes in the shot path.
        internal bool HasSmoothedCameraOffset;
        internal Vector3 SmoothedCameraOffset;
        internal Vector3 CameraOffsetVelocity;
        // The shot's aim point moves independently from the aircraft centre. This is what
        // lets the camera look ahead, pan past the aircraft, or frame a second aircraft.
        internal bool HasSmoothedAimOffset;
        internal Vector3 SmoothedAimOffset;
        internal Vector3 AimOffsetVelocity;
        internal bool HasSmoothedAimRotation;
        internal Quaternion SmoothedAimRotation;
        // Detail anchors are selected once at shot start and then follow their owning aircraft.
        internal Transform DetailAnchor;
        internal Aircraft FormationAircraft;
        // Aircraft geometry is sampled once when a shot starts. The local-space bounds
        // follow aircraft rotation without repeatedly walking the render hierarchy.
        internal Aircraft FramingAircraft;
        internal Bounds AircraftLocalBounds;
        internal bool HasAircraftLocalBounds;
        internal Transform DetailFramingRoot;
        internal Bounds DetailLocalBounds;
        internal bool HasDetailLocalBounds;
        internal Aircraft FormationFramingAircraft;
        internal Bounds FormationLocalBounds;
        internal bool HasFormationLocalBounds;
        // Aircraft-framing correction is kept separate from the authored shot path.
        // Hysteresis prevents threshold chatter; the scalar correction is smoothed
        // independently so the camera's intentional movement remains untouched.
        internal bool FramingCorrectionActive;
        internal bool FramingEmergencyActive;
        internal bool HasSmoothedFramingCorrection;
        internal float SmoothedFramingCorrection;
        internal float FramingCorrectionVelocity;
        // The mod owns the FOV it renders: it is kept here and written to the camera, never
        // read back from the camera as the starting point of the next frame.
        internal float OutputFov;
        internal bool HasOutputFov;
        internal CameraStateManager LastCamera;
        // Set in LeaveState prefix when the player deliberately changes camera mode.
        internal bool SuppressReturnTransitionOnExit;
        // Last valid rendered pose. Keep this snapshot because the stock TV camera can
        // briefly calculate an invalid pose while its followed pilot/aircraft is being lost.
        internal bool HasLastSafeCameraPose;
        internal Vector3 LastSafeCameraPivotPosition;
        internal Quaternion LastSafeCameraRotation;
        internal float LastSafeCameraFov;
        internal bool FirstEffectFrame;
        internal float CompositionDistanceScale = 1f;
        internal float CompositionHeightScale = 1f;
        internal float CompositionForwardOffset;
        internal float CompositionLateralOffset;
        internal float CompositionVerticalOffset;
        internal float AimForwardOffset;
        internal float AimLateralOffset;
        internal float AimVerticalOffset;
        internal float FovRandomOffset;
        internal float ZoomRandomOffset;
        internal float FovMultiplier = 1f;
        internal float ZoomMultiplier = 1f;
        internal float RollMultiplier = 1f;
        internal float RollBaseAngle;
        internal float RollWaveAmplitude;
        internal float RollWaveFrequency;
        internal float RollStartAngle;
        internal float RollEndAngle;
        internal float SmoothedRollAngle;
        internal float RollVelocity;
        internal float SmoothedBankAngle;
        internal float BankAngleVelocity;
    }

    // Stores the last cinematic pose and blends it into the pose selected by the
    // game's standard camera after CameraTVState has been left.
    internal sealed class CameraReturnTransition
    {
        internal Vector3 StartPivotPosition;
        internal Quaternion StartCameraRotation;
        internal float StartFov;
        internal Vector3 TargetPivotPosition;
        internal Quaternion TargetCameraRotation;
        internal float TargetFov;
        internal float Duration;
        internal float Elapsed;
        internal int StartFrame;
        internal bool HasTargetPose;
        internal Vector3 LastAppliedPivotPosition;
        internal Quaternion LastAppliedCameraRotation;
        internal float LastAppliedFov;
        internal bool HasLastAppliedPose;
        internal bool WaitForCameraStateExit;
        // Require consecutive plausible samples before trusting the new camera state.
        // A single frame during pilot ejection can contain a bogus pivot position.
        internal bool HasCandidateSample;
        internal Vector3 LastCandidatePivotPosition;
        internal Quaternion LastCandidateCameraRotation;
        internal float LastCandidateFov;
    }

    internal static class ShotDirector
    {
        internal const int TotalShotCount = 60;
        private const float MinimumCameraHeight = 1.7f;
        // Keep manual TV-camera input subtle so the player can reframe a shot
        // without breaking the authored cinematic composition.
        private const float MaximumManualPanAngle = 20f;
        private const float MaximumManualTiltAngle = 12f;

        private const float FormationMaximumDistance = 1200f;
        // Speed limits for the aircraft-framing correction, relative to the aircraft. The correction
        // used to be able to jump by tens of metres within a single frame; the audio listener rides
        // on the camera, so such a jump was heard as a one-frame pitch glitch (always downwards,
        // because framing only ever moves the camera away from the aircraft).
        private const float FramingSpeedLimitPerSize = 2.0f;
        private const float FramingSpeedLimitMinimum = 30f;
        private const float FramingEmergencySpeedFactor = 2.5f;

        private static readonly CinematicShot[] AllShots =
            {
            CinematicShot.SideTracking,
                CinematicShot.RearChase,
                CinematicShot.FrontQuarterTracking,
                CinematicShot.OverheadTracking,
                CinematicShot.FullOrbit,
                CinematicShot.HalfOrbit,
                CinematicShot.CorkscrewOrbit,
                CinematicShot.HeadOnPass,
                CinematicShot.LowAltitudeFlyby,
                CinematicShot.LateralFlyby,
                CinematicShot.BankingFollow,
                CinematicShot.DollyZoom,
                CinematicShot.LowAngleReveal,
                CinematicShot.TelephotoTracking,
                CinematicShot.CockpitSide,
                CinematicShot.EngineShot,
                CinematicShot.WingShot,
                CinematicShot.FormationShot,
                CinematicShot.WideAngleHero,
                CinematicShot.RearUndersideHero,
                CinematicShot.WideScenicTracking,
                CinematicShot.FovReveal,
                CinematicShot.AggressiveFrontQuarter,
                CinematicShot.CloseSidePortrait,
                CinematicShot.UndersidePortrait,
                CinematicShot.AfterburnerHero,
                CinematicShot.UltraWidePerspective,
                CinematicShot.DiagonalOrbit,
                CinematicShot.HighToLowOrbit,
                CinematicShot.ReverseOrbit,
                CinematicShot.ExtremeTelephoto,
                CinematicShot.WideToTele,
                CinematicShot.DutchOrbit,
                CinematicShot.DelayedPan,
                CinematicShot.GroundBackdropPass,
                CinematicShot.RearNozzleTelephoto,
                CinematicShot.QuarterNozzleTelephoto,
                CinematicShot.CockpitFrontQuarter,
                CinematicShot.CockpitOverShoulder,
                CinematicShot.WingtipLookBack,
                CinematicShot.TailQuarterPortrait,
                CinematicShot.FrontUndersideSweep,
                CinematicShot.HighRearChase,
                CinematicShot.LowFrontRise,
                CinematicShot.SideTelephoto,
                CinematicShot.HeadOnTelephoto,
                CinematicShot.OverheadOrbit,
                CinematicShot.UnderbellyOrbit,
                CinematicShot.CraneRise,
                CinematicShot.FrontDollyIn,
                CinematicShot.SidePullBack,
                CinematicShot.RearSweep,
                CinematicShot.NoseSweep,
                CinematicShot.SideGlide,
                CinematicShot.DutchRearChase,
                CinematicShot.DutchFrontLow,
                CinematicShot.LowRearCenter,
                CinematicShot.HighFrontQuarter,
                CinematicShot.NozzleWideClose,
                CinematicShot.TeleOrbit
        };
        private static readonly Queue<CinematicShot> RecentShotHistory =
            new Queue<CinematicShot>();
        private static readonly List<CinematicShot> EligibleShotScratch =
            new List<CinematicShot>(TotalShotCount);
        private static readonly List<CinematicShot> UnexcludedShotScratch =
            new List<CinematicShot>(TotalShotCount);
        private static readonly Dictionary<CameraTVState, ShotRuntime> Runtimes =
            new Dictionary<CameraTVState, ShotRuntime>();
        private static readonly Dictionary<CameraStateManager, CameraReturnTransition>
            CameraReturnTransitions = new Dictionary<CameraStateManager, CameraReturnTransition>();
        // Set only while a real user-facing camera-mode command is executing.
        // This distinguishes a deliberate mode change from camera loss caused by
        // pilot death/ejection or the game clearing its followed unit.
        private static readonly HashSet<CameraStateManager> ManualCameraSwitchRequests =
            new HashSet<CameraStateManager>();
        private static readonly List<CameraStateManager> CompletedCameraReturns =
            new List<CameraStateManager>();

        // Sources whose Doppler was zeroed on the followed aircraft (only those the game does not
        // already control through Unit.SetDoppler), with their original levels. UnityEngine.AudioSource
        // is reached through reflection so the project needs no reference to UnityEngine.AudioModule.
        private static readonly Type AudioSourceType = AccessTools.TypeByName("UnityEngine.AudioSource");
        private static readonly PropertyInfo DopplerLevelProperty = AudioSourceType == null
            ? null
            : AccessTools.Property(AudioSourceType, "dopplerLevel");
        private static readonly List<Component> DopplerSuppressedSources = new List<Component>();
        private static readonly List<float> DopplerSuppressedLevels = new List<float>();
        private static readonly HashSet<Component> DopplerSuppressedLookup = new HashSet<Component>();

        private static readonly FieldInfo CameraField =
            AccessTools.Field(typeof(CameraTVState), "cam");
        private static readonly FieldInfo TargetSizeField =
            AccessTools.Field(typeof(CameraTVState), "targetSize");
        private static readonly FieldInfo FovAdjustmentField =
            AccessTools.Field(typeof(CameraTVState), "FOVAdjustment");
        private static readonly FieldInfo ShotTimeField =
            AccessTools.Field(typeof(CameraTVState), "shotTime");
        private static readonly FieldInfo PanTiltViewField =
            AccessTools.Field(typeof(CameraTVState), "panTiltView");
        private static readonly FieldInfo DesiredPanTiltViewField =
            AccessTools.Field(typeof(CameraTVState), "desiredPanTiltView");
        private static readonly FieldInfo TransitionTimerField =
            AccessTools.Field(typeof(CameraTVState), "transitionTimer");
        private static readonly MethodInfo GetTVCamPointMethod = AccessTools.Method(
            typeof(CameraTVState), "GetTVCamPoint");
        private static bool HasPendingManualShot;
        private static CinematicShot PendingManualShot;
        private static bool HasManualShotOverride;
        private static CinematicShot ManualShotOverride;
        internal static CinematicShot[] GetRandomPoolShots()
        {
            return (CinematicShot[])AllShots.Clone();
        }
        internal static void RequestManualShot(CinematicShot shot)
        {
            PendingManualShot = shot;
            HasPendingManualShot = true;
            if (CinemaCinematicCameraModePlugin.ModLog != null)
            {
                CinemaCinematicCameraModePlugin.ModLog.LogInfo(
                    "Manual shot requested: " + shot + ". It will start on the next TV-camera update.");
            }
        }
        internal static void Clear()
        {
            RestoreSuppressedDoppler();
            Runtimes.Clear();
            CameraReturnTransitions.Clear();
            ManualCameraSwitchRequests.Clear();
            CompletedCameraReturns.Clear();
            RecentShotHistory.Clear();
            EligibleShotScratch.Clear();
            UnexcludedShotScratch.Clear();
            HasPendingManualShot = false;
            HasManualShotOverride = false;
        }

        internal static void BeginManualCameraSwitch(CameraStateManager camera)
        {
            if (camera != null)
                ManualCameraSwitchRequests.Add(camera);
        }

        internal static void EndManualCameraSwitch(CameraStateManager camera)
        {
            if (camera != null)
                ManualCameraSwitchRequests.Remove(camera);
        }

        private static bool IsManualCameraSwitchRequested(CameraStateManager camera)
        {
            return camera != null && ManualCameraSwitchRequests.Contains(camera);
        }

        internal static void Begin(CameraTVState state)
        {
            // Reset the native free-look offset once when entering TV-camera mode.
            // Do not reset it for every new shot: the player's framing adjustment
            // should persist while the cinematic sequence changes compositions.
            ResetPanTilt(state);

            CameraStateManager camera = CameraField == null
                ? null
                : CameraField.GetValue(state) as CameraStateManager;
            if (camera != null)
                CameraReturnTransitions.Remove(camera);

            Runtimes[state] = new ShotRuntime();
        }

        // Called before the game's LeaveState code changes the camera pose.
        // The reason for leaving is determined from the actual user-input entry points
        // (Switch View or a CameraControlUI mode button), never from whether an aircraft
        // Rigidbody happens to remain alive. All other exits are treated as loss of control
        // and receive the configured smooth hand-off.
        internal static void PrepareForExit(CameraTVState state)
        {
            ShotRuntime runtime;
            bool hasRuntime = Runtimes.TryGetValue(state, out runtime);
            CameraStateManager camera = runtime != null ? runtime.LastCamera : null;
            if (camera == null && CameraField != null && state != null)
            {
                try
                {
                    camera = CameraField.GetValue(state) as CameraStateManager;
                }
                catch
                {
                    camera = null;
                }
            }

            // A return requested because the pilot was lost must not sample the TV camera's
            // own invalid target. The LeaveState prefix is the point where the game actually
            // hands control to the normal camera, so release the pending return here.
            CameraReturnTransition pendingTransition;
            if (camera != null && CameraReturnTransitions.TryGetValue(camera, out pendingTransition))
                pendingTransition.WaitForCameraStateExit = false;

            if (!hasRuntime || runtime == null || !runtime.HasActiveShot)
                return;

            if (IsManualCameraSwitchRequested(camera))
            {
                runtime.SuppressReturnTransitionOnExit = true;
                return;
            }

            BeginCameraReturnTransition(state, runtime, camera);
        }

        internal static void End(CameraTVState state)
        {
            RestoreDoppler(state);
            ShotRuntime runtime;
            if (Runtimes.TryGetValue(state, out runtime) && runtime.HasActiveShot)
            {
                if (runtime.SuppressReturnTransitionOnExit)
                {
                    runtime.HasActiveShot = false;
                    runtime.HasOutputFov = false;
                    Runtimes.Remove(state);
                    return;
                }

                CameraStateManager camera = runtime.LastCamera;
                if (camera == null && CameraField != null && state != null)
                {
                    try
                    {
                        camera = CameraField.GetValue(state) as CameraStateManager;
                    }
                    catch
                    {
                        camera = null;
                    }
                }

                // Any exit not explicitly marked as a user command is involuntary or
                // game-driven, even when followingRB is still valid (e.g. pilot ejection).
                BeginCameraReturnTransition(state, runtime, camera);
            }
            Runtimes.Remove(state);
        }

        private static void BeginCameraReturnTransition(
            CameraTVState state, ShotRuntime runtime, CameraStateManager preferredCamera,
            bool waitForCameraStateExit = false)
        {
            if (runtime == null || !runtime.HasActiveShot)
                return;

            // OriginalTv is the game's own fallback camera and should keep its native exit behavior.
            if (!IsTrackingShot(runtime.ActiveShot))
            {
                runtime.HasActiveShot = false;
                runtime.HasOutputFov = false;
                return;
            }

            float duration = CinemaCinematicCameraModePlugin.ReturnToStandardDuration != null
                ? Mathf.Clamp(CinemaCinematicCameraModePlugin.ReturnToStandardDuration.Value, 0f, 2f)
                : 1f;

            CameraStateManager camera = preferredCamera != null
                ? preferredCamera
                : runtime.LastCamera;
            if (camera == null && CameraField != null && state != null)
            {
                try
                {
                    camera = CameraField.GetValue(state) as CameraStateManager;
                }
                catch
                {
                    camera = null;
                }
            }

            bool hadOutputFov = runtime.HasOutputFov;
            float outputFov = runtime.OutputFov;
            runtime.HasActiveShot = false;
            runtime.HasOutputFov = false;

            if (duration <= 0f || camera == null || camera.cameraPivot == null)
                return;

            // Do not restart a transition already created by the target-loss check.
            if (CameraReturnTransitions.ContainsKey(camera))
                return;

            CameraReturnTransition transition = new CameraReturnTransition();
            bool hasSafePose = runtime.HasLastSafeCameraPose &&
                (runtime.LastCamera == null || runtime.LastCamera == camera);
            transition.StartPivotPosition = hasSafePose
                ? runtime.LastSafeCameraPivotPosition
                : camera.cameraPivot.position;
            transition.StartCameraRotation = hasSafePose
                ? runtime.LastSafeCameraRotation
                : camera.transform.rotation;
            transition.StartFov = hasSafePose
                ? runtime.LastSafeCameraFov
                : (camera.mainCamera != null
                    ? (hadOutputFov ? outputFov : camera.mainCamera.fieldOfView)
                    : 60f);
            transition.TargetPivotPosition = transition.StartPivotPosition;
            transition.TargetCameraRotation = transition.StartCameraRotation;
            transition.TargetFov = transition.StartFov;
            transition.Duration = duration;
            transition.StartFrame = Time.frameCount;
            transition.WaitForCameraStateExit = waitForCameraStateExit;
            transition.HasTargetPose = false;
            transition.HasLastAppliedPose = false;
            CameraReturnTransitions[camera] = transition;

        }

        // Called after the game's camera updates (plugin LateUpdate has execution order 32000).
        // We preserve the cinematic pose through the state hand-off, then blend toward the
        // standard camera pose. If the standard camera keeps moving, its latest pose is tracked.
        internal static void UpdateCameraReturnTransitions()
        {
            if (CameraReturnTransitions.Count == 0)
                return;

            CompletedCameraReturns.Clear();
            foreach (KeyValuePair<CameraStateManager, CameraReturnTransition> pair in CameraReturnTransitions)
            {
                CameraStateManager camera = pair.Key;
                CameraReturnTransition transition = pair.Value;
                if (camera == null || transition == null || camera.cameraPivot == null)
                {
                    CompletedCameraReturns.Add(camera);
                    continue;
                }

                // Do not let the stock LeaveState reset flash for one rendered frame.
                if (Time.frameCount <= transition.StartFrame)
                {
                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                // A target-loss transition can begin before the game leaves CameraTVState.
                // Keep the last safe pose until LeaveState confirms that the normal camera
                // has taken over; otherwise we would blend toward the TV camera's broken target.
                if (transition.WaitForCameraStateExit)
                {
                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                // Do not sample the destination during the first three frames after the
                // state hand-off. The game may still be clearing the ejected pilot's target
                // and can publish a transient camera position during this period.
                if (Time.frameCount < transition.StartFrame + 4)
                {
                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                Vector3 candidatePosition = camera.cameraPivot.position;
                Quaternion candidateRotation = camera.transform.rotation;
                float candidateFov = camera.mainCamera != null
                    ? camera.mainCamera.fieldOfView
                    : transition.TargetFov;

                if (!IsFinite(candidatePosition) || !IsFinite(candidateRotation) ||
                        !IsFinite(candidateFov) || candidateFov <= 0f || candidateFov >= 180f)
                {
                    // Ignore invalid values rather than feeding NaN/Infinity into Lerp/Slerp.
                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                if (!transition.HasCandidateSample)
                {
                    transition.LastCandidatePivotPosition = candidatePosition;
                    transition.LastCandidateCameraRotation = candidateRotation;
                    transition.LastCandidateFov = candidateFov;
                    transition.HasCandidateSample = true;

                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                // A second consecutive sample must agree with the first. This filters a
                // one-frame coordinate spike without preventing a normally moving camera
                // from becoming the return destination.
                float maxSampleStep = Mathf.Max(250f, Time.unscaledDeltaTime * 5000f);
                bool candidateIsContinuous =
                    (candidatePosition - transition.LastCandidatePivotPosition).magnitude <= maxSampleStep &&
                    Quaternion.Angle(candidateRotation, transition.LastCandidateCameraRotation) <= 80f &&
                    Mathf.Abs(candidateFov - transition.LastCandidateFov) <= 35f;

                if (!candidateIsContinuous)
                {
                    transition.LastCandidatePivotPosition = candidatePosition;
                    transition.LastCandidateCameraRotation = candidateRotation;
                    transition.LastCandidateFov = candidateFov;
                    ApplyReturnPose(camera, transition.StartPivotPosition,
                        transition.StartCameraRotation, transition.StartFov);
                    transition.LastAppliedPivotPosition = transition.StartPivotPosition;
                    transition.LastAppliedCameraRotation = transition.StartCameraRotation;
                    transition.LastAppliedFov = transition.StartFov;
                    transition.HasLastAppliedPose = true;
                    continue;
                }

                transition.LastCandidatePivotPosition = candidatePosition;
                transition.LastCandidateCameraRotation = candidateRotation;
                transition.LastCandidateFov = candidateFov;

                bool cameraUpdatedByGame = !transition.HasLastAppliedPose ||
                    (candidatePosition - transition.LastAppliedPivotPosition).sqrMagnitude > 0.0004f ||
                    Quaternion.Angle(candidateRotation, transition.LastAppliedCameraRotation) > 0.25f ||
                    Mathf.Abs(candidateFov - transition.LastAppliedFov) > 0.1f;

                if (cameraUpdatedByGame || !transition.HasTargetPose)
                {
                    transition.TargetPivotPosition = candidatePosition;
                    transition.TargetCameraRotation = candidateRotation;
                    transition.TargetFov = candidateFov;
                    transition.HasTargetPose = true;
                }

                transition.Elapsed += Time.unscaledDeltaTime;
                float progress = transition.Duration > 0f
                    ? SmoothStep(transition.Elapsed / transition.Duration)
                    : 1f;

                Vector3 blendedPosition = Vector3.Lerp(
                    transition.StartPivotPosition, transition.TargetPivotPosition, progress);
                Quaternion blendedRotation = Quaternion.Slerp(
                    transition.StartCameraRotation, transition.TargetCameraRotation, progress);
                float blendedFov = Mathf.Lerp(
                    transition.StartFov, transition.TargetFov, progress);

                ApplyReturnPose(camera, blendedPosition, blendedRotation, blendedFov);
                transition.LastAppliedPivotPosition = blendedPosition;
                transition.LastAppliedCameraRotation = blendedRotation;
                transition.LastAppliedFov = blendedFov;
                transition.HasLastAppliedPose = true;

                if (transition.Elapsed >= transition.Duration)
                {
                    ApplyReturnPose(camera, transition.TargetPivotPosition,
                        transition.TargetCameraRotation, transition.TargetFov);
                    CompletedCameraReturns.Add(camera);
                }
            }

            for (int i = 0; i < CompletedCameraReturns.Count; i++)
            {
                // The key may be a destroyed Unity object (Unity's overloaded == null
                // would be true), but the managed reference is still a valid dictionary key.
                CameraReturnTransitions.Remove(CompletedCameraReturns[i]);
            }
            CompletedCameraReturns.Clear();
        }

        private static void ApplyReturnPose(
            CameraStateManager camera, Vector3 pivotPosition, Quaternion cameraRotation, float fov)
        {
            if (camera == null || camera.cameraPivot == null)
                return;

            // Start/target positions above are read from Transform.position (world space).
            // Write them back in the same space. SetCameraPivotPosition expects a game-space
            // position and converts it to local space; using it here converted an already
            // transformed camera position a second time during the return blend.
            camera.cameraPivot.position = pivotPosition;
            camera.transform.rotation = cameraRotation;
            if (camera.mainCamera != null)
                camera.mainCamera.fieldOfView = fov;
        }

        private static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        private static bool IsFinite(Quaternion value)
        {
            return IsFinite(value.x) && IsFinite(value.y) &&
                IsFinite(value.z) && IsFinite(value.w);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static void CaptureLastSafeCameraPose(ShotRuntime runtime, CameraStateManager camera)
        {
            if (runtime == null || camera == null || camera.cameraPivot == null)
                return;

            Vector3 position = camera.cameraPivot.position;
            Quaternion rotation = camera.transform.rotation;
            float fov = camera.mainCamera != null ? camera.mainCamera.fieldOfView : 60f;
            if (!IsFinite(position) || !IsFinite(rotation) || !IsFinite(fov) ||
                    fov <= 0f || fov >= 180f)
                return;

            runtime.LastSafeCameraPivotPosition = position;
            runtime.LastSafeCameraRotation = rotation;
            runtime.LastSafeCameraFov = fov;
            runtime.HasLastSafeCameraPose = true;
        }
        private static ShotRuntime GetRuntime(CameraTVState state)
        {
            ShotRuntime runtime;
            if (!Runtimes.TryGetValue(state, out runtime))
            {
                runtime = new ShotRuntime();
                Runtimes.Add(state, runtime);
            }
            return runtime;
        }
        private static bool IsTrackingShot(CinematicShot shot)
        {
            return shot != CinematicShot.OriginalTv;
        }

        private static bool DopplerSuppressionEnabled
        {
            get
            {
                return CinemaCinematicCameraModePlugin.DisableDopplerDuringShots == null ||
                    CinemaCinematicCameraModePlugin.DisableDopplerDuringShots.Value;
            }
        }

        // The vanilla TV camera is a static camera, so EnterState leaves Doppler ON for the followed
        // unit. Our camera travels with the aircraft, exactly like the vanilla Orbit/Chase cameras
        // (which call SetDoppler(false) for that reason). With Doppler on, the AudioListener velocity
        // is derived from the camera's frame-to-frame movement, so any one-frame discontinuity of the
        // camera (a shot cut, a collision correction, an origin shift) becomes an audible pitch
        // glitch: high or low depending on whether the camera is ahead of or behind the aircraft.
        private static void ApplyDopplerPolicy(CameraStateManager camera, bool cinematicShotActive)
        {
            bool suppress = cinematicShotActive && DopplerSuppressionEnabled;
            if (!suppress)
                RestoreSuppressedDoppler();
            if (camera == null)
                return;
            Unit unit = camera.followingUnit;
            if (unit == null)
                return;
            try
            {
                // Registered sources (engines, intakes, guns...) are handled by the game itself.
                unit.SetDoppler(!suppress);
                // Everything else on the aircraft (propellers, fans, ...) keeps Unity's default
                // Doppler level of 1 and would still pitch-shift on any camera hiccup.
                if (suppress)
                    SuppressUnregisteredDoppler(unit);
            }
            catch
            {
            }
        }

        private static void SuppressUnregisteredDoppler(Unit unit)
        {
            if (AudioSourceType == null || DopplerLevelProperty == null)
                return;
            Component[] sources = unit.GetComponentsInChildren(AudioSourceType, true);
            for (int i = 0; i < sources.Length; i++)
            {
                Component source = sources[i];
                if (source == null || DopplerSuppressedLookup.Contains(source))
                    continue;
                float level = (float)DopplerLevelProperty.GetValue(source, null);
                if (level <= 0f)
                    continue;
                DopplerSuppressedLookup.Add(source);
                DopplerSuppressedSources.Add(source);
                DopplerSuppressedLevels.Add(level);
                DopplerLevelProperty.SetValue(source, 0f, null);
            }
        }

        private static void RestoreSuppressedDoppler()
        {
            for (int i = 0; i < DopplerSuppressedSources.Count; i++)
            {
                Component source = DopplerSuppressedSources[i];
                if (source != null && DopplerLevelProperty != null)
                    DopplerLevelProperty.SetValue(source, DopplerSuppressedLevels[i], null);
            }
            DopplerSuppressedSources.Clear();
            DopplerSuppressedLevels.Clear();
            DopplerSuppressedLookup.Clear();
        }

        private static bool IsEngineAnchorShot(CinematicShot shot)
        {
            return shot == CinematicShot.EngineShot || shot == CinematicShot.AfterburnerHero ||
                shot == CinematicShot.RearNozzleTelephoto ||
                shot == CinematicShot.QuarterNozzleTelephoto ||
                shot == CinematicShot.NozzleWideClose;
        }

        private static bool IsWingAnchorShot(CinematicShot shot)
        {
            return shot == CinematicShot.WingShot || shot == CinematicShot.WingtipLookBack;
        }

        // Shots whose camera can pass close to the ground or sea.
        private static bool UsesTerrainClearance(CinematicShot shot)
        {
            switch (shot)
            {
                case CinematicShot.LowAltitudeFlyby:
                case CinematicShot.LowAngleReveal:
                case CinematicShot.RearUndersideHero:
                case CinematicShot.UndersidePortrait:
                case CinematicShot.FrontUndersideSweep:
                case CinematicShot.LowFrontRise:
                case CinematicShot.UnderbellyOrbit:
                case CinematicShot.CraneRise:
                case CinematicShot.DutchFrontLow:
                case CinematicShot.LowRearCenter:
                    return true;
                default:
                    return false;
            }
        }

        // Shots that look at one small part of the aircraft (or away from their anchor) are framed
        // by their authored geometry; requiring the whole aircraft or the anchor's bounds in frame
        // would only push their camera away.
        private static bool IsFramingExempt(CinematicShot shot)
        {
            return shot == CinematicShot.RearNozzleTelephoto ||
                shot == CinematicShot.QuarterNozzleTelephoto ||
                shot == CinematicShot.NozzleWideClose ||
                shot == CinematicShot.CockpitOverShoulder ||
                shot == CinematicShot.WingtipLookBack;
        }

        // Called when the TV camera state is left: give Doppler back to the game. The next camera
        // state (orbit, cockpit, chase) then applies its own setting in its EnterState.
        private static void RestoreDoppler(CameraTVState state)
        {
            ShotRuntime runtime;
            Runtimes.TryGetValue(state, out runtime);
            CameraStateManager camera = runtime != null ? runtime.LastCamera : null;
            if (camera == null && CameraField != null && state != null)
            {
                try
                {
                    camera = CameraField.GetValue(state) as CameraStateManager;
                }
                catch
                {
                    camera = null;
                }
            }
            ApplyDopplerPolicy(camera, false);
        }

        private static bool HasUsableCinematicTarget(CameraStateManager camera)
        {
            if (camera == null || camera.cameraPivot == null || camera.followingRB == null)
                return false;

            // A destroyed Unity object can keep a managed wrapper briefly; ReferenceEquals
            // distinguishes that wrapper from a true null before checking Unity's fake-null.
            Aircraft aircraft = camera.followingUnit as Aircraft;
            if (!ReferenceEquals(aircraft, null))
            {
                if (aircraft == null || aircraft.disabled || aircraft.HasEjected())
                    return false;

                // Player control belongs to the primary (index 0) pilot. The aircraft and
                // its Rigidbody can remain alive after that pilot is killed or ejected.
                Pilot[] pilots = aircraft.pilots;
                if (pilots != null && pilots.Length > 0)
                {
                    Pilot primaryPilot = pilots[0];
                    if (ReferenceEquals(primaryPilot, null) || primaryPilot == null ||
                            primaryPilot.dead || primaryPilot.ejected)
                        return false;
                }
            }

            return true;
        }

        internal static bool ChooseAndPlaceShot(CameraTVState state, Vector3 targetPosition,
            Vector3 targetVelocity)
        {
            CameraStateManager camera = CameraField == null
            ? null
            : CameraField.GetValue(state) as CameraStateManager;
            if (camera == null || camera.cameraPivot == null)
                return true;

            CameraReturnTransitions.Remove(camera);
            ShotRuntime runtime = GetRuntime(state);
            Aircraft primaryAircraft = camera.followingUnit as Aircraft;
            Aircraft formationAircraft = FindFormationAircraft(primaryAircraft);
            CinematicShot shot;
            if (HasManualShotOverride)
            {
                shot = ManualShotOverride;
                HasManualShotOverride = false;
                RecordShotSelection(shot);
                if (CinemaCinematicCameraModePlugin.ModLog != null)
                {
                    CinemaCinematicCameraModePlugin.ModLog.LogInfo(
                        "Playing manually requested cinematic shot: " + shot + ".");
                }
            }
            else
            {
                shot = ChooseNextShot(formationAircraft != null);
            }
            runtime.ActiveShot = shot;
            runtime.HasActiveShot = true;
            // Re-assert on every shot (vanilla EnterState has just switched Doppler on).
            ApplyDopplerPolicy(camera, IsTrackingShot(shot));
            runtime.ShotElapsed = 0f;
            runtime.ShotDuration = GetShotDuration(shot);
            runtime.SpeedCurve = (CameraSpeedCurve)UnityEngine.Random.Range(0, 4);
            runtime.SideSign = UnityEngine.Random.value < 0.5f ? -1f : 1f;
            runtime.OrbitStartAngle = UnityEngine.Random.Range(0f, 360f);
            runtime.OrbitSweepDegrees = GetOrbitSweep(shot);
            InitializeShotVariation(runtime, GetTargetSize(state));
            InitializeShotMultipliers(runtime, shot);
            InitializeShotSkip(runtime, shot);
            runtime.FormationAircraft = shot == CinematicShot.FormationShot ?
                formationAircraft : null;
            runtime.DetailAnchor = null;
            runtime.HasSmoothedHeading = false;
            runtime.HasSmoothedCameraOffset = false;
            runtime.SmoothedCameraOffset = Vector3.zero;
            runtime.CameraOffsetVelocity = Vector3.zero;
            runtime.HasSmoothedAimOffset = false;
            runtime.SmoothedAimOffset = Vector3.zero;
            runtime.AimOffsetVelocity = Vector3.zero;
            runtime.HasSmoothedAimRotation = false;
            runtime.FramingCorrectionActive = false;
            runtime.FramingEmergencyActive = false;
            runtime.HasSmoothedFramingCorrection = false;
            runtime.SmoothedFramingCorrection = 0f;
            runtime.FramingCorrectionVelocity = 0f;
            runtime.HasOutputFov = false;
            runtime.FirstEffectFrame = true;
            runtime.SmoothedBankAngle = 0f;
            runtime.BankAngleVelocity = 0f;
            if (IsEngineAnchorShot(shot))
                runtime.DetailAnchor = ChooseEngineAnchor(primaryAircraft);
            else if (IsWingAnchorShot(shot))
                runtime.DetailAnchor = ChooseWingAnchor(primaryAircraft, runtime.SideSign);
            InitializeAircraftFraming(runtime, primaryAircraft, GetTargetSize(state));
            if (shot == CinematicShot.OriginalTv)
                return true;

            DisableNativeCameraTransition(state);
            if (HasUsableCinematicTarget(camera))
            {
                runtime.LastCamera = camera;
                ApplyShotCameraPosition(state, camera, runtime);
                ApplyCinematicAimAndEffects(state, camera, runtime);
                CaptureLastSafeCameraPose(runtime, camera);
            }
            LogShotContext(shot, runtime.FormationAircraft);
            return false;
        }
        private static void InitializeShotVariation(ShotRuntime runtime, float size)
        {
            float variation = Mathf.Clamp01(
                CinemaCinematicCameraModePlugin.CompositionVariation != null
                    ? CinemaCinematicCameraModePlugin.CompositionVariation.Value
                    : 0.7f);
            runtime.CompositionDistanceScale = UnityEngine.Random.Range(1f - 0.075f *
                variation, 1f + 0.075f * variation);
            runtime.CompositionHeightScale = UnityEngine.Random.Range(1f - 0.12f * variation,
                1f + 0.12f * variation);
            runtime.CompositionForwardOffset = UnityEngine.Random.Range(-0.16f, 0.16f) *
                size * variation;
            runtime.CompositionLateralOffset = UnityEngine.Random.Range(-0.18f, 0.18f) * size
            * variation;
            runtime.CompositionVerticalOffset = UnityEngine.Random.Range(-0.08f, 0.08f) * size
            * variation;
            runtime.AimForwardOffset = UnityEngine.Random.Range(-0.10f, 0.14f) * size *
                variation;
            runtime.AimLateralOffset = UnityEngine.Random.Range(-0.13f, 0.13f) * size *
                variation;
            runtime.AimVerticalOffset = UnityEngine.Random.Range(-0.06f, 0.08f) * size *
                variation;
            runtime.FovRandomOffset = UnityEngine.Random.Range(-3.5f, 3.5f) * variation;
            runtime.ZoomRandomOffset = UnityEngine.Random.Range(-0.055f, 0.055f) *
                variation;
            runtime.RollBaseAngle = UnityEngine.Random.Range(-3.5f, 3.5f) * variation;
            runtime.RollWaveAmplitude = UnityEngine.Random.Range(1.5f, 5.5f) * variation;
            runtime.RollWaveFrequency = UnityEngine.Random.Range(0.75f, 1.25f);
            runtime.RollStartAngle = Mathf.Lerp(
                -6f * runtime.SideSign,
                UnityEngine.Random.Range(-10f, 10f),
                variation);
            runtime.RollEndAngle = Mathf.Lerp(
                18f * runtime.SideSign,
                UnityEngine.Random.Range(-22f, 22f),

                variation);
            runtime.SmoothedRollAngle = 0f;
            runtime.RollVelocity = 0f;
            runtime.ShotDuration *= UnityEngine.Random.Range(1f - 0.06f * variation, 1f + 0.06f
                * variation);
        }
        private static float ChooseRangeMultiplier(ConfigEntry<string> rangeEntry)
        {
            if (rangeEntry == null || string.IsNullOrWhiteSpace(rangeEntry.Value))
                return 1f;

            string[] parts = rangeEntry.Value.Split(';');
            if (parts.Length != 2)
                return 1f;

            float min;
            float max;
            bool minParsed = float.TryParse(parts[0].Trim(), NumberStyles.Float,
                CultureInfo.CurrentCulture, out min) ||
                float.TryParse(parts[0].Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out min);
            bool maxParsed = float.TryParse(parts[1].Trim(), NumberStyles.Float,
                CultureInfo.CurrentCulture, out max) ||
                float.TryParse(parts[1].Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out max);
            if (!minParsed || !maxParsed ||
                    float.IsNaN(min) || float.IsInfinity(min) ||
                float.IsNaN(max) || float.IsInfinity(max))
            {
                return 1f;
            }

            if (min > max)
            {
                float temporary = min;
                min = max;
                max = temporary;
            }

            return UnityEngine.Random.Range(min, max);
        }

        private static void InitializeShotMultipliers(
            ShotRuntime runtime, CinematicShot shot)
        {
            ConfigEntry<string> fovRangeEntry;
            runtime.FovMultiplier =
                CinemaCinematicCameraModePlugin.ShotFovRangeEntries.TryGetValue(
                shot, out fovRangeEntry)
            ? ChooseRangeMultiplier(fovRangeEntry)
            : 1f;

            ConfigEntry<string> zoomRangeEntry;
            runtime.ZoomMultiplier =
                CinemaCinematicCameraModePlugin.ShotZoomRangeEntries.TryGetValue(
                shot, out zoomRangeEntry)
            ? ChooseRangeMultiplier(zoomRangeEntry)
            : 1f;

            ConfigEntry<string> rollRangeEntry;
            runtime.RollMultiplier =
                CinemaCinematicCameraModePlugin.ShotRollRangeEntries.TryGetValue(
                shot, out rollRangeEntry)
            ? ChooseRangeMultiplier(rollRangeEntry)
            : 1f;
        }

        // Keep enough of every shot available to show its authored camera movement.
        private const float MinimumPlayableShotFraction = 0.25f;
        private const float MinimumPlayableShotSeconds = 3f;

        private static bool TryParseNumber(string text, out float value)
        {
            string trimmed = text == null ? string.Empty : text.Trim();
            if (!float.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
                !float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                value = 0f;
                return false;
            }
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // Parses "maxStartSkip;maxEndSkip". Invalid values mean no skipping.
        private static void ParseSkipRange(string text, out float maxStartPercent,
            out float maxEndPercent)
        {
            maxStartPercent = 0f;
            maxEndPercent = 0f;
            if (string.IsNullOrWhiteSpace(text))
                return;
            string[] parts = text.Split(';');
            if (parts.Length != 2)
                return;
            float first;
            float second;
            if (!TryParseNumber(parts[0], out first) || !TryParseNumber(parts[1], out second))
                return;
            maxStartPercent = Mathf.Clamp(first, 0f, 100f);
            maxEndPercent = Mathf.Clamp(second, 0f, 100f);
        }

        // Randomly trims the beginning and end once per shot. Values are percentages
        // of the shot's timeline; camera movement joins/leaves the authored path in progress.
        private static void InitializeShotSkip(ShotRuntime runtime, CinematicShot shot)
        {
            runtime.SkipStartFraction = 0f;
            runtime.ShotEndElapsed = runtime.ShotDuration;
            if (!IsTrackingShot(shot))
                return;

            float maxStartPercent = 0f;
            float maxEndPercent = 0f;
            ConfigEntry<string> skipEntry;
            if (CinemaCinematicCameraModePlugin.ShotSkipRangeEntries.TryGetValue(shot, out skipEntry) &&
                    skipEntry != null)
            {
                ParseSkipRange(skipEntry.Value, out maxStartPercent, out maxEndPercent);
            }

            float start = maxStartPercent > 0f
                ? UnityEngine.Random.Range(0f, maxStartPercent) / 100f
                : 0f;
            float end = maxEndPercent > 0f
                ? UnityEngine.Random.Range(0f, maxEndPercent) / 100f
                : 0f;

            // Keep a minimum playable part; if both ends together skip too much, scale them down.
            float duration = Mathf.Max(runtime.ShotDuration, 0.001f);
            float minimumPlayable = Mathf.Clamp01(Mathf.Max(
                MinimumPlayableShotFraction, MinimumPlayableShotSeconds / duration));
            float maximumTotal = 1f - minimumPlayable;
            float total = start + end;
            if (total > maximumTotal && total > 0f)
            {
                float scale = maximumTotal / total;
                start *= scale;
                end *= scale;
            }

            runtime.SkipStartFraction = start;
            // Camera position, FOV and ZOOM all use this same elapsed time. SKIP therefore
            // selects a point on the new shot's timeline without easing from the previous shot.
            runtime.ShotElapsed = runtime.ShotDuration * start;
            runtime.ShotEndElapsed = runtime.ShotDuration * (1f - end);
        }

        private static CinematicShot ChooseNextShot(bool formationAvailable)
        {
            int requestedExclusionCount =
                CinemaCinematicCameraModePlugin.RecentShotExclusionCount == null
            ? 4
            : CinemaCinematicCameraModePlugin.RecentShotExclusionCount.Value;
            requestedExclusionCount = Mathf.Clamp(requestedExclusionCount, 0,
                TotalShotCount);
            EligibleShotScratch.Clear();
            for (int i = 0; i < AllShots.Length; i++)
            {
                CinematicShot candidate = AllShots[i];
                if (!IsShotEnabled(candidate))
                    continue;
                if (candidate == CinematicShot.FormationShot && !formationAvailable)
                    continue;
                EligibleShotScratch.Add(candidate);
            }
            if (EligibleShotScratch.Count == 0)
            {
                if (CinemaCinematicCameraModePlugin.ModLog != null)
                {
                    CinemaCinematicCameraModePlugin.ModLog.LogWarning(
                        "All cinematic shots are disabled or unavailable. Falling back to the game's vanilla TV camera.");
                }
                return CinematicShot.OriginalTv;
            }
            // At least one currently eligible shot must become available again after all
            // other eligible shots have played. The history itself always retains up to 17
            // selections, so changing the slider while playing does not discard recent data.
            int effectiveExclusionCount = Mathf.Min(
                requestedExclusionCount,
                Mathf.Max(EligibleShotScratch.Count - 1, 0));
            while (RecentShotHistory.Count > TotalShotCount - 1)
                RecentShotHistory.Dequeue();

            CinematicShot[] history = RecentShotHistory.ToArray();
            int recentStart = Mathf.Max(0, history.Length - effectiveExclusionCount);
            UnexcludedShotScratch.Clear();
            for (int i = 0; i < EligibleShotScratch.Count; i++)
            {
                CinematicShot candidate = EligibleShotScratch[i];
                bool isRecent = false;
                for (int historyIndex = recentStart; historyIndex < history.Length; historyIndex++)
                {
                    if (history[historyIndex] == candidate)
                    {
                        isRecent = true;
                        break;
                    }
                }
                if (!isRecent)
                    UnexcludedShotScratch.Add(candidate);
            }
            // Since effectiveExclusionCount is always smaller than the eligible pool,
            // at least one shot must be available. Keep a safe fallback for damaged state.
            CinematicShot selected = UnexcludedShotScratch.Count > 0
            ? UnexcludedShotScratch[UnityEngine.Random.Range(0,
                UnexcludedShotScratch.Count)]
            : EligibleShotScratch[UnityEngine.Random.Range(0, EligibleShotScratch.Count)];
            RecordShotSelection(selected);
            LogShotSelection(selected, requestedExclusionCount, effectiveExclusionCount);
            return selected;
        }
        private static bool IsShotEnabled(CinematicShot shot)
        {
            ConfigEntry<bool> setting;
            if (CinemaCinematicCameraModePlugin.ShotEnabledEntries.TryGetValue(shot, out setting)
                    && setting != null)
            return setting.Value;
            // Until the settings have been bound during plugin startup, preserve the old default.
            return true;
        }
        private static void RecordShotSelection(CinematicShot shot)
        {
            RecentShotHistory.Enqueue(shot);

            while (RecentShotHistory.Count > TotalShotCount - 1)
                RecentShotHistory.Dequeue();
        }
        private static void LogShotSelection(
            CinematicShot selected, int requestedExclusionCount, int effectiveExclusionCount)
        {
            if (CinemaCinematicCameraModePlugin.ModLog == null)
                return;
            CinemaCinematicCameraModePlugin.ModLog.LogInfo(
                "Selected cinematic shot: " + selected +
                "; recent-shot exclusion: requested=" + requestedExclusionCount +
                ", effective=" + effectiveExclusionCount +
                ", eligible pool=" + EligibleShotScratch.Count +
                "; recent history: [" + string.Join(", ", RecentShotHistory.ToArray()) + "]");
        }
        private static void LogShotContext(CinematicShot shot, Aircraft formationAircraft)
        {
            if (shot == CinematicShot.FormationShot && CinemaCinematicCameraModePlugin.ModLog != null)
            {
                CinemaCinematicCameraModePlugin.ModLog.LogInfo(
                    "Formation Shot target: " +
                    (formationAircraft != null ? formationAircraft.name : "none"));
            }
        }
        private static Aircraft FindFormationAircraft(Aircraft primary)
        {
            if (primary == null || primary.disabled || primary.rb == null)
                return null;
            // Use the game's own registry, not FindObjectsOfType. This runs only when a new
            // shot is selected, never per frame. Prefer the same faction when one is assigned.
            if (UnitRegistry.allAircraft == null)
                return null;
            Aircraft nearest = null;
            float nearestSqrDistance = FormationMaximumDistance *
                FormationMaximumDistance;
            Vector3 origin = primary.transform.position;
            FactionHQ faction = primary.NetworkHQ;
            for (int i = 0; i < UnitRegistry.allAircraft.Count; i++)
            {
                Aircraft candidate = UnitRegistry.allAircraft[i];

                if (candidate == null || candidate == primary || candidate.disabled || candidate.rb
                        == null)
                continue;
                if (faction != null && candidate.NetworkHQ != faction)
                    continue;
                float sqrDistance = (candidate.transform.position - origin).sqrMagnitude;
                if (sqrDistance < sizeFloor(primary) || sqrDistance >= nearestSqrDistance)
                    continue;
                nearestSqrDistance = sqrDistance;
                nearest = candidate;
            }
            return nearest;
        }
        private static float sizeFloor(Aircraft aircraft)
        {
            float size = 20f;
            if (aircraft != null && aircraft.definition != null)
            {
                size = Mathf.Max(aircraft.definition.length, aircraft.definition.width);
            }
            return Mathf.Max(size * size * 4f, 100f);
        }
        private static Transform ChooseEngineAnchor(Aircraft aircraft)
        {
            if (aircraft == null)
                return null;
            if (aircraft.engines != null)
            {
                List<IEngine> engines = aircraft.engines;
                for (int attempt = 0; attempt < engines.Count; attempt++)
                {
                    int index = UnityEngine.Random.Range(0, engines.Count);
                    IEngine engine = engines[index];
                    if (engine != null && engine.transform != null)
                        return engine.transform;
                }
            }
            if (aircraft.engineStates != null)
            {
                for (int i = 0; i < aircraft.engineStates.Count; i++)
                {

                    IEngine engine = aircraft.engineStates[i];
                    if (engine != null && engine.transform != null)
                        return engine.transform;
                }
            }
            return null;
        }
        private static Transform ChooseWingAnchor(Aircraft aircraft, float sideSign)
        {
            if (aircraft == null || aircraft.partLookup == null)
                return null;
            Transform best = null;
            float bestLateralDistance = 0f;
            for (int i = 0; i < aircraft.partLookup.Count; i++)
            {
                UnitPart part = aircraft.partLookup[i];
                if (part == null || part.IsDetached() || !(part is AeroPart))
                    continue;
                Transform partTransform = part.transform;
                if (partTransform == null)
                    continue;
                float localX = aircraft.transform.InverseTransformPoint(partTransform.position).x;
                float signedLateral = localX * sideSign;
                if (signedLateral > bestLateralDistance)
                {
                    bestLateralDistance = signedLateral;
                    best = partTransform;
                }
            }
            return best;
        }
        internal static void BeforeUpdate(CameraTVState state, CameraStateManager camera)
        {
            ShotRuntime runtime;
            if (!Runtimes.TryGetValue(state, out runtime))
                return;
            // Manual requests are consumed on the camera's update thread. A request made from
            // ConfigurationManager is therefore safe even when the button was clicked between
            // game updates. If no TV camera is active yet, the request remains queued.

            if (HasPendingManualShot && camera != null && camera.followingRB != null &&
                    !IsGameCameraTransitioning(state) && GetTVCamPointMethod != null)
            {
                CinematicShot requestedShot = PendingManualShot;
                HasPendingManualShot = false;
                HasManualShotOverride = true;
                ManualShotOverride = requestedShot;
                try
                {
                    GetTVCamPointMethod.Invoke(
                        state,
                        new object[] { camera.followingRB.transform.position,
                            camera.followingRB.linearVelocity });
                }
                catch (Exception exception)
                {
                    HasManualShotOverride = false;
                    CinemaCinematicCameraModePlugin.ModLog.LogError(
                        "Could not manually start cinematic shot " + requestedShot + ": " +
                        exception);
                }
                runtime = GetRuntime(state);
            }
            if (!runtime.HasActiveShot)
                return;
            if (IsTrackingShot(runtime.ActiveShot))
            {
                DisableNativeCameraTransition(state);
                if (ShotTimeField != null)
                    ShotTimeField.SetValue(state, 0f);
            }
            if (!HasUsableCinematicTarget(camera))
            {
                BeginCameraReturnTransition(state, runtime, camera, true);
                return;
            }
            ApplyShotCameraPosition(state, camera, runtime);
        }

        private static void ApplyShotCameraPosition(
            CameraTVState state, CameraStateManager camera, ShotRuntime runtime)
        {
            if (state == null || camera == null || camera.followingRB == null ||
                    camera.cameraPivot == null || runtime == null || !runtime.HasActiveShot ||
                    !IsTrackingShot(runtime.ActiveShot))
                return;

            Rigidbody targetBody = camera.followingRB;
            UpdateSmoothedHeading(runtime, targetBody);
            Vector3 targetPosition = targetBody.transform.position;
            Vector3 currentShotPosition = GetCurrentShotPosition(
                state, camera, runtime, targetPosition);
            currentShotPosition = SmoothTrackingPosition(
                state, runtime, targetPosition, currentShotPosition);

            float aircraftSize = GetTargetSize(state);
            if (UsesTerrainClearance(runtime.ActiveShot))
            {
                currentShotPosition = KeepCameraAboveTerrain(
                    currentShotPosition, targetPosition, aircraftSize);
            }

            float phase = GetShotPhase(runtime, runtime.ShotElapsed);
            Vector3 finalPosition = ApplyShotZoom(
                targetPosition, currentShotPosition, runtime, phase, aircraftSize);
            finalPosition = EnforceAircraftFraming(
                state, camera, runtime, targetPosition, finalPosition, phase);
            finalPosition = EnforceAircraftCameraClearance(
                targetPosition, finalPosition, aircraftSize);
            SetCameraPivotPosition(camera, finalPosition);
        }

        internal static void AfterUpdate(CameraTVState state, CameraStateManager camera)
        {
            ShotRuntime runtime;
            if (!Runtimes.TryGetValue(state, out runtime) || !runtime.HasActiveShot)
                return;

            if (IsTrackingShot(runtime.ActiveShot))
                DisableNativeCameraTransition(state);
            // The game accumulates the player's free-look input in desiredPanTiltView,
            // then smooths panTiltView toward it. Clamping only the value used for the
            // rendered rotation leaves these internal values free to grow without bound.
            // After the stock update, clamp both values so reversing input immediately
            // moves away from the limit instead of first having to unwind the hidden excess.
            ClampNativePanTiltState(state);

            if (IsTrackingShot(runtime.ActiveShot) && ShotTimeField != null)
                ShotTimeField.SetValue(state, 0f);
            if (!HasUsableCinematicTarget(camera))
            {
                BeginCameraReturnTransition(state, runtime, camera, true);
                return;
            }
            runtime.LastCamera = camera;
            ApplyCinematicAimAndEffects(state, camera, runtime);
            CaptureLastSafeCameraPose(runtime, camera);
            if (!IsTrackingShot(runtime.ActiveShot))
                return;
            runtime.ShotElapsed += Time.deltaTime;
            if (runtime.ShotElapsed >= runtime.ShotEndElapsed && GetTVCamPointMethod != null)
            {
                try
                {
                    GetTVCamPointMethod.Invoke(
                        state,
                        new object[] { camera.followingRB.transform.position,
                            camera.followingRB.linearVelocity });
                }
                catch (Exception exception)
                {

                    CinemaCinematicCameraModePlugin.ModLog.LogError(
                        "Could not start the next cinematic shot: " + exception);
                    runtime.ShotElapsed = runtime.ShotDuration * runtime.SkipStartFraction;
                }
            }
        }
        private static Vector3 GetCurrentShotPosition(
            CameraTVState state, CameraStateManager camera, ShotRuntime runtime, Vector3
            targetPosition)
        {
            return CalculateTrackingPosition(
                state,
                camera,
                runtime,
                targetPosition,
                runtime.SmoothedHeading,
                GetShotPhase(runtime, runtime.ShotElapsed));
        }
        private static Vector3 CalculateTrackingPosition(
            CameraTVState state,
            CameraStateManager camera,
            ShotRuntime runtime,
            Vector3 targetPosition,
            Vector3 heading,
            float phase)
        {
            Vector3 authoredPosition = CalculateBaseTrackingPosition(
                state, camera, runtime, targetPosition, heading, phase);
            Vector3 forward = heading.sqrMagnitude > 0.001f
            ? Vector3.ProjectOnPlane(heading, Vector3.up).normalized
            : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            if (right.sqrMagnitude < 0.001f)
                right = Vector3.right;
            Vector3 offset = authoredPosition - targetPosition;
            float forwardOffset = Vector3.Dot(offset, forward);
            float lateralOffset = Vector3.Dot(offset, right);
            float verticalOffset = Vector3.Dot(offset, Vector3.up);
            Vector3 variedOffset =
                forward * (forwardOffset * runtime.CompositionDistanceScale +
                runtime.CompositionForwardOffset) +
                right * (lateralOffset * runtime.CompositionDistanceScale +
                runtime.CompositionLateralOffset) +

                Vector3.up * (verticalOffset * runtime.CompositionHeightScale +
                runtime.CompositionVerticalOffset);
            return targetPosition + variedOffset;
        }
        private static Vector3 CalculateBaseTrackingPosition(
            CameraTVState state,
            CameraStateManager camera,
            ShotRuntime runtime,
            Vector3 targetPosition,
            Vector3 heading,
            float phase)
        {
            Vector3 forward = heading.sqrMagnitude > 0.001f ? heading.normalized :
                Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            if (right.sqrMagnitude < 0.001f)
                right = Vector3.right;
            float size = GetTargetSize(state);
            float smoothPhase = phase;
            Aircraft aircraft = camera.followingUnit as Aircraft;
            switch (runtime.ActiveShot)
            {
                case CinematicShot.SideTracking:
                        {
                        float angle = Mathf.Lerp(-18f, 18f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = right * Mathf.Cos(angle) - forward * Mathf.Sin(angle);
                        float height = size * (0.48f + 0.12f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.15f) + Vector3.up * height;
                    }
                case CinematicShot.RearChase:
                        {
                        float angle = Mathf.Lerp(-10f, 10f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.88f + 0.12f * smoothPhase);
                        return targetPosition + radial * (size * 4.0f) + Vector3.up * height;
                    }
                case CinematicShot.FrontQuarterTracking:
                        {
                        float angle = Mathf.Lerp(-12f, 12f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;

                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.68f + 0.12f * smoothPhase);
                        return targetPosition + radial * (size * 3.25f) + Vector3.up * height;
                    }
                case CinematicShot.OverheadTracking:
                        {
                        float angle = Mathf.Lerp(-28f, 28f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = right * Mathf.Cos(angle) + forward * Mathf.Sin(angle);
                        float height = size * (3.8f + 0.22f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + Vector3.up * height + radial * (size * 0.95f);
                    }
                case CinematicShot.FullOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (1.0f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 4.15f) + Vector3.up * height;
                    }
                case CinematicShot.HalfOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.92f + 0.12f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.75f) + Vector3.up * height;
                    }
                case CinematicShot.CorkscrewOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.96f + 0.22f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.85f) + Vector3.up * height;
                    }
                case CinematicShot.HeadOnPass:
                        {
                        // Start ahead of the aircraft, then travel around its nose toward a
                        // front-quarter/side composition. Radius stays tied to aircraft size.
                        float angle = Mathf.Lerp(-8f, 72f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);

                        float distance = size * (3.05f + 0.12f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.58f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.LateralFlyby:
                        {
                        // A smooth side arc that moves from the forward quarter to the rear
                        // quarter while continuing to track the aircraft at a bounded distance.
                        float angle = Mathf.Lerp(-31f, 31f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = right * Mathf.Cos(angle) - forward * Mathf.Sin(angle);
                        float distance = size * (3.0f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.46f + 0.05f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.LowAltitudeFlyby:
                        {
                        Vector3 point = targetPosition - forward * (size * 3.15f) +
                            right * (runtime.SideSign * size * 2.0f) +
                            Vector3.up * (size * 0.10f);
                        return point;
                    }
                case CinematicShot.BankingFollow:
                        {
                        float angle = Mathf.Lerp(-12f, 12f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.94f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 4.1f) + Vector3.up * height;
                    }
                case CinematicShot.DollyZoom:
                        {
                        // Move closer while opening the lens. The matching FOV curve below
                        // compensates for most of the distance change, creating the classic
                        // spatial-compression effect without losing the aircraft from frame.
                        float distance = Mathf.Lerp(size * 4.8f, size * 2.1f, smoothPhase);
                        Vector3 radialDirection = (-forward * 0.72f + right * (runtime.SideSign *
                                0.62f)).normalized;
                        return targetPosition + radialDirection * distance + Vector3.up * (size * 0.58f);
                    }
                case CinematicShot.LowAngleReveal:
                        {
                        float distance = size * 3.55f;

                        float height = size * Mathf.Lerp(0.12f, 0.62f, smoothPhase);
                        Vector3 radial = -forward * 0.93f + right * (runtime.SideSign * 0.36f);
                        return targetPosition + radial.normalized * distance + Vector3.up * height;
                    }
                case CinematicShot.TelephotoTracking:
                        {
                        float angle = Mathf.Lerp(-7f, 7f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.88f + 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.45f) + Vector3.up * height;
                    }
                case CinematicShot.CockpitSide:
                        {
                        Vector3 anchor = aircraft != null && aircraft.cockpit != null
                        ? aircraft.cockpit.transform.position
                        : targetPosition + forward * (size * 0.2f);
                        float angle = Mathf.Lerp(-13f, 13f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = right * Mathf.Cos(angle) - forward * Mathf.Sin(angle);
                        float height = size * (0.32f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return anchor + radial * (size * 2.15f) + Vector3.up * height;
                    }
                case CinematicShot.EngineShot:
                        {
                        Transform engine = runtime.DetailAnchor;
                        if (engine == null)
                            return targetPosition - forward * (size * 1.35f) + Vector3.up * (size * 0.45f);
                        Vector3 engineForward = engine.forward.sqrMagnitude > 0.001f ?
                            engine.forward.normalized : forward;
                        Vector3 engineRight = engine.right.sqrMagnitude > 0.001f ?
                            engine.right.normalized : right;
                        return engine.position - engineForward * (size * 1.10f) +
                            engineRight * (runtime.SideSign * size * 0.72f) +
                            Vector3.up * (size * 0.28f);
                    }
                case CinematicShot.WingShot:
                        {
                        if (runtime.DetailAnchor == null)
                        {
                            float width = aircraft != null && aircraft.definition != null
                            ? aircraft.definition.width
                            : size * 1.2f;

                            Vector3 fallbackWing = targetPosition + right * (runtime.SideSign * width *
                                0.36f);
                            return fallbackWing + forward * (size * 0.75f) + Vector3.up * (size * 0.48f);
                        }
                        Vector3 wingPoint = runtime.DetailAnchor.position;
                        Vector3 wingSide = aircraft != null ? aircraft.transform.right : right;
                        return wingPoint + forward * (size * 0.65f) +
                            wingSide * (runtime.SideSign * size * 0.72f) +
                            Vector3.up * (size * 0.32f);
                    }
                case CinematicShot.FormationShot:
                        {
                        Aircraft wingman = runtime.FormationAircraft;
                        if (wingman == null || wingman.disabled || wingman.rb == null)
                            return targetPosition - forward * (size * 4.3f) + Vector3.up * (size * 1.1f);
                        Vector3 wingmanPosition = wingman.transform.position;
                        Vector3 midpoint = (targetPosition + wingmanPosition) * 0.5f;
                        Vector3 pairHeading = GetPairHeading(camera.followingRB, wingman.rb,
                            forward);
                        Vector3 pairRight = Vector3.Cross(Vector3.up, pairHeading).normalized;
                        float separation = Vector3.Distance(targetPosition, wingmanPosition);
                        float distance = Mathf.Max(size * 4.3f, separation * 1.35f);
                        float lateral = Mathf.Lerp(-0.15f, 0.25f, smoothPhase) * size;
                        return midpoint - pairHeading * distance + Vector3.up * (size * 1.35f) +
                            pairRight * (runtime.SideSign * size * 0.6f + lateral);
                    }
                case CinematicShot.WideAngleHero:
                        {
                        // Close front-quarter portrait with a wide lens: the whole aircraft
                        // remains readable while filling substantially more of the frame.
                        float angle = Mathf.Lerp(30f, 52f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (2.12f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.54f + 0.07f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.RearUndersideHero:
                        {
                        // Low aft-quarter view aimed at the belly, wing roots and engine area.
                        float angle = Mathf.Lerp(12f, 30f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);

                        float distance = size * 2.65f;
                        float height = size * (-0.12f + 0.04f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.WideScenicTracking:
                        {
                        // Wider environmental framing; aircraft intentionally sits off-centre.
                        float angle = Mathf.Lerp(-12f, 10f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * 4.15f;
                        float height = size * (1.18f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.FovReveal:
                        {
                        // A deliberate telephoto-to-wide reveal. The camera approaches as the
                        // lens opens, keeping the aircraft dominant instead of letting it vanish.
                        float angle = Mathf.Lerp(34f, 48f, smoothPhase) *
                            runtime.SideSign * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = Mathf.Lerp(size * 4.0f, size * 2.05f, smoothPhase);
                        float height = size * Mathf.Lerp(0.78f, 0.55f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.AggressiveFrontQuarter:
                        {
                        float angle = Mathf.Lerp(34f, 54f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = Mathf.Lerp(size * 2.25f, size * 1.85f, smoothPhase);
                        float height = size * (0.50f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.CloseSidePortrait:
                        {
                        float longitudinal = Mathf.Lerp(0.62f, -0.42f, smoothPhase);
                        float distance = size * (1.42f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.34f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + right * (runtime.SideSign * distance) +
                            forward * (longitudinal * size) + Vector3.up * height;
                    }
                case CinematicShot.UndersidePortrait:

                        {
                        float angle = Mathf.Lerp(18f, 48f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.0f, 1.75f, smoothPhase);
                        float height = size * (-0.22f - 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.AfterburnerHero:
                        {
                        Transform engine = runtime.DetailAnchor;
                        if (engine != null)
                        {
                            Vector3 engineForward = engine.forward.sqrMagnitude > 0.001f
                            ? engine.forward.normalized
                            : forward;
                            Vector3 engineRight = engine.right.sqrMagnitude > 0.001f
                            ? engine.right.normalized
                            : right;
                            float sideOffset = Mathf.Lerp(0.38f, 0.72f, smoothPhase) * runtime.SideSign;
                            return engine.position - engineForward * (size * 1.45f) +
                                engineRight * (size * sideOffset) + Vector3.up * (size * 0.20f);
                        }
                        return targetPosition - forward * (size * 2.25f) +
                            right * (runtime.SideSign * size * 0.62f) + Vector3.up * (size * 0.30f);
                    }
                case CinematicShot.UltraWidePerspective:
                        {
                        float angle = Mathf.Lerp(38f, 62f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (1.92f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.52f + 0.06f * smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.DiagonalOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * Mathf.Lerp(-0.10f, 1.85f, smoothPhase) +
                            size * 0.18f * Mathf.Sin(smoothPhase * Mathf.PI * 2f);
                        float distance = size * (3.15f + 0.18f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;

                    }
                case CinematicShot.HighToLowOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * Mathf.Lerp(2.25f, 0.28f, smoothPhase);
                        float distance = size * (3.45f - 0.25f * smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.ReverseOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.90f + 0.14f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.85f) + Vector3.up * height;
                    }
                case CinematicShot.ExtremeTelephoto:
                        {
                        float angle = Mathf.Lerp(-8f, 8f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (5.15f + 0.22f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.95f + 0.08f * smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.WideToTele:
                        {
                        float angle = Mathf.Lerp(30f, 48f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = Mathf.Lerp(size * 2.05f, size * 5.0f, smoothPhase);
                        float height = size * Mathf.Lerp(0.56f, 0.92f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.DutchOrbit:
                        {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.88f + 0.20f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float distance = size * 3.55f;

                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.DelayedPan:
                        {
                        float angle = Mathf.Lerp(-28f, 26f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (3.25f + 0.12f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.72f + 0.06f * smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.GroundBackdropPass:
                    {
                        // High above and slightly to one side, looking steeply down so the ground
                        // (or sea) fills the background behind the aircraft. The camera drifts
                        // forward along the flight line.
                        float lateral = runtime.SideSign * size * Mathf.Lerp(0.55f, 0.95f, smoothPhase);
                        float longitudinal = size * Mathf.Lerp(-0.85f, 0.35f, smoothPhase);
                        float height = size * (3.35f + 0.18f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + right * lateral + forward * longitudinal +
                            Vector3.up * height;
                    }
                case CinematicShot.RearNozzleTelephoto:
                    {
                        // Long lens from behind and slightly above, packed tight on the nozzles and
                        // tail. The camera backs off a little while the lens opens.
                        Vector3 anchorPoint = runtime.DetailAnchor != null
                            ? runtime.DetailAnchor.position
                            : targetPosition - forward * (size * 0.40f);
                        float lateral = Mathf.Lerp(-0.30f, 0.30f, smoothPhase) * runtime.SideSign;
                        float distance = size * Mathf.Lerp(2.5f, 3.3f, smoothPhase);
                        float height = size * (0.40f + 0.05f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return anchorPoint - forward * distance + right * (size * lateral) +
                            Vector3.up * height;
                    }
                case CinematicShot.QuarterNozzleTelephoto:
                    {
                        // Rear three-quarter view from slightly below the exhaust line while the
                        // lens tightens onto the engine.
                        Vector3 anchorPoint = runtime.DetailAnchor != null
                            ? runtime.DetailAnchor.position
                            : targetPosition - forward * (size * 0.40f);
                        float angle = Mathf.Lerp(38f, 56f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.4f, 2.9f, smoothPhase);
                        float height = size * Mathf.Lerp(-0.02f, 0.26f, smoothPhase);
                        return anchorPoint + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.CockpitFrontQuarter:
                    {
                        Vector3 anchor = aircraft != null && aircraft.cockpit != null
                        ? aircraft.cockpit.transform.position
                        : targetPosition + forward * (size * 0.2f);
                        float angle = Mathf.Lerp(24f, 44f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(1.90f, 1.72f, smoothPhase);
                        float height = size * (0.10f + 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return anchor + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.CockpitOverShoulder:
                    {
                        Vector3 anchor = aircraft != null && aircraft.cockpit != null
                        ? aircraft.cockpit.transform.position
                        : targetPosition + forward * (size * 0.2f);
                        return anchor - forward * (size * Mathf.Lerp(1.25f, 1.00f, smoothPhase)) +
                            right * (runtime.SideSign * size * 0.34f) +
                            Vector3.up * (size * Mathf.Lerp(0.50f, 0.42f, smoothPhase));
                    }
                case CinematicShot.WingtipLookBack:
                    {
                        Vector3 wingSide = aircraft != null ? aircraft.transform.right : right;
                        Vector3 wingPoint = runtime.DetailAnchor != null
                            ? runtime.DetailAnchor.position
                            : targetPosition + right * (runtime.SideSign * size * 0.45f);
                        return wingPoint +
                            wingSide * (runtime.SideSign * size * Mathf.Lerp(0.50f, 0.70f, smoothPhase)) +
                            forward * (size * Mathf.Lerp(0.55f, 0.20f, smoothPhase)) +
                            Vector3.up * (size * 0.10f);
                    }
                case CinematicShot.TailQuarterPortrait:
                    {
                        float angle = Mathf.Lerp(28f, 52f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (2.2f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.58f + 0.08f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.FrontUndersideSweep:
                    {
                        float angle = Mathf.Lerp(18f, 52f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.35f, 2.0f, smoothPhase);
                        float height = size * (-0.32f - 0.05f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.HighRearChase:
                    {
                        float angle = Mathf.Lerp(-14f, 14f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.35f, 2.9f, smoothPhase);
                        float height = size * Mathf.Lerp(2.3f, 1.7f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.LowFrontRise:
                    {
                        float angle = Mathf.Lerp(38f, 14f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(3.0f, 2.5f, smoothPhase);
                        float height = size * Mathf.Lerp(-0.30f, 0.55f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.SideTelephoto:
                    {
                        float angle = Mathf.Lerp(-9f, 9f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = right * Mathf.Cos(angle) - forward * Mathf.Sin(angle);
                        float distance = size * (5.1f + 0.2f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.20f + 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.HeadOnTelephoto:
                    {
                        float angle = Mathf.Lerp(-14f, 14f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * 5.2f;
                        float height = size * (0.34f + 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.OverheadOrbit:
                    {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (3.05f + 0.15f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 1.75f) + Vector3.up * height;
                    }
                case CinematicShot.UnderbellyOrbit:
                    {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * Mathf.Lerp(-0.62f, -0.28f, smoothPhase);
                        return targetPosition + radial * (size * 3.5f) + Vector3.up * height;
                    }
                case CinematicShot.CraneRise:
                    {
                        // A pure vertical move: the camera rises along a fixed line beside the
                        // aircraft while keeping it framed.
                        float longitudinal = size * Mathf.Lerp(0.90f, 0.20f, smoothPhase);
                        float height = size * Mathf.Lerp(-0.25f, 1.85f, smoothPhase);
                        return targetPosition + right * (runtime.SideSign * size * 2.7f) +
                            forward * longitudinal + Vector3.up * height;
                    }
                case CinematicShot.FrontDollyIn:
                    {
                        float angle = Mathf.Lerp(30f, 22f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(5.1f, 2.35f, smoothPhase);
                        float height = size * Mathf.Lerp(0.70f, 0.42f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.SidePullBack:
                    {
                        float distance = size * Mathf.Lerp(2.1f, 4.9f, smoothPhase);
                        float height = size * Mathf.Lerp(0.30f, 0.70f, smoothPhase);
                        return targetPosition + right * (runtime.SideSign * distance) +
                            forward * (size * Mathf.Lerp(0.35f, -0.10f, smoothPhase)) +
                            Vector3.up * height;
                    }
                case CinematicShot.RearSweep:
                    {
                        float angle = Mathf.Lerp(-46f, 46f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.80f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.3f) + Vector3.up * height;
                    }
                case CinematicShot.NoseSweep:
                    {
                        float angle = Mathf.Lerp(-48f, 48f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * (3.4f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        float height = size * (0.52f + 0.06f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.SideGlide:
                    {
                        // Parallel to the aircraft, gliding along its whole length. The direction
                        // of travel is random per play.
                        float direction = runtime.OrbitStartAngle < 180f ? 1f : -1f;
                        float longitudinal = size * Mathf.Lerp(-1.35f, 1.35f, smoothPhase) * direction;
                        float height = size * (0.30f + 0.05f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + right * (runtime.SideSign * size * 2.7f) +
                            forward * longitudinal + Vector3.up * height;
                    }
                case CinematicShot.DutchRearChase:
                    {
                        float angle = Mathf.Lerp(-16f, 16f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.62f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 3.1f) + Vector3.up * height;
                    }
                case CinematicShot.DutchFrontLow:
                    {
                        float angle = Mathf.Lerp(30f, 46f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.7f, 2.3f, smoothPhase);
                        float height = size * (-0.18f + 0.05f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.LowRearCenter:
                    {
                        float angle = Mathf.Lerp(-5f, 5f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = -forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.6f, 2.2f, smoothPhase);
                        float height = size * (-0.30f - 0.04f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.HighFrontQuarter:
                    {
                        float angle = Mathf.Lerp(38f, 22f, smoothPhase) * runtime.SideSign *
                            Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float distance = size * Mathf.Lerp(2.9f, 2.5f, smoothPhase);
                        float height = size * Mathf.Lerp(1.55f, 1.15f, smoothPhase);
                        return targetPosition + radial * distance + Vector3.up * height;
                    }
                case CinematicShot.NozzleWideClose:
                    {
                        // Wide lens right behind the engine: exhaust glow and tail structure
                        // wrap around the frame, in contrast with the telephoto nozzle shots.
                        Vector3 anchorPoint = runtime.DetailAnchor != null
                            ? runtime.DetailAnchor.position
                            : targetPosition - forward * (size * 0.40f);
                        float lateral = Mathf.Lerp(0.30f, 0.55f, smoothPhase) * runtime.SideSign;
                        return anchorPoint - forward * (size * Mathf.Lerp(1.35f, 1.70f, smoothPhase)) +
                            right * (size * lateral) +
                            Vector3.up * (size * Mathf.Lerp(0.14f, 0.30f, smoothPhase));
                    }
                case CinematicShot.TeleOrbit:
                    {
                        float angle = (runtime.OrbitStartAngle + smoothPhase *
                            runtime.OrbitSweepDegrees) * Mathf.Deg2Rad;
                        Vector3 radial = forward * Mathf.Cos(angle) + right * Mathf.Sin(angle);
                        float height = size * (0.65f + 0.10f * Mathf.Sin(smoothPhase * Mathf.PI));
                        return targetPosition + radial * (size * 5.2f) + Vector3.up * height;
                    }
                default:
                        return targetPosition - forward * (size * 4f) + Vector3.up * size;
            }
        }
        private static void InitializeAircraftFraming(ShotRuntime runtime, Aircraft aircraft, float fallbackSize)
        {
            if (runtime == null)
                return;

            runtime.FramingAircraft = aircraft;
            runtime.HasAircraftLocalBounds = false;
            runtime.HasDetailLocalBounds = false;
            runtime.DetailFramingRoot = null;
            runtime.FormationFramingAircraft = null;
            runtime.HasFormationLocalBounds = false;

            if (aircraft == null)
                return;

            runtime.HasAircraftLocalBounds = TryGetAircraftLocalBounds(
                aircraft, null, true, fallbackSize, out runtime.AircraftLocalBounds);

            switch (runtime.ActiveShot)
            {
                case CinematicShot.CockpitSide:
                case CinematicShot.CockpitFrontQuarter:
                    if (aircraft.cockpit != null)
                        runtime.DetailFramingRoot = aircraft.cockpit.transform;
                    break;
                case CinematicShot.EngineShot:
                case CinematicShot.WingShot:
                case CinematicShot.AfterburnerHero:
                    runtime.DetailFramingRoot = runtime.DetailAnchor;
                    break;
            }

            if (runtime.DetailFramingRoot != null)
            {
                runtime.HasDetailLocalBounds = TryGetAircraftLocalBounds(
                    aircraft, runtime.DetailFramingRoot, false, 0f,
                    out runtime.DetailLocalBounds);
            }

            if (runtime.ActiveShot == CinematicShot.FormationShot &&
                    runtime.FormationAircraft != null && !runtime.FormationAircraft.disabled)
            {
                runtime.FormationFramingAircraft = runtime.FormationAircraft;
                runtime.HasFormationLocalBounds = TryGetAircraftLocalBounds(
                    runtime.FormationAircraft, null, true, fallbackSize,
                    out runtime.FormationLocalBounds);
            }
        }

        private static bool TryGetAircraftLocalBounds(
            Aircraft aircraft,
            Transform subtreeRoot,
            bool includeAircraftDefinition,
            float fallbackSize,
            out Bounds localBounds)
        {
            localBounds = new Bounds(Vector3.zero, Vector3.zero);
            if (aircraft == null || aircraft.transform == null)
                return false;

            bool hasBounds = false;

            // Definition dimensions provide a stable fallback and prevent missing or
            // unusually small render meshes from producing an undersized camera volume.
            if (includeAircraftDefinition && aircraft.definition != null)
            {
                float length = Mathf.Max(Mathf.Abs(aircraft.definition.length), 1f);
                float width = Mathf.Max(Mathf.Abs(aircraft.definition.width), 1f);
                float height = Mathf.Max(
                    Mathf.Min(length, width) * 0.18f,
                    Mathf.Max(fallbackSize * 0.20f, 1.5f));
                localBounds = new Bounds(Vector3.zero, new Vector3(width, height, length));
                hasBounds = true;
            }

            MeshFilter[] meshFilters = aircraft.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < meshFilters.Length; i++)
            {
                MeshFilter filter = meshFilters[i];
                if (filter == null || filter.sharedMesh == null ||
                        !IsInsideFramingRoot(filter.transform, subtreeRoot))
                    continue;

                EncapsulateMeshBounds(
                    aircraft, filter.transform, filter.sharedMesh.bounds,
                    ref localBounds, ref hasBounds);
            }

            SkinnedMeshRenderer[] skinnedRenderers =
                aircraft.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < skinnedRenderers.Length; i++)
            {
                SkinnedMeshRenderer renderer = skinnedRenderers[i];
                if (renderer == null || renderer.sharedMesh == null ||
                        !IsInsideFramingRoot(renderer.transform, subtreeRoot))
                    continue;

                EncapsulateMeshBounds(
                    aircraft, renderer.transform, renderer.sharedMesh.bounds,
                    ref localBounds, ref hasBounds);
            }

            return hasBounds;
        }

        private static bool IsInsideFramingRoot(Transform candidate, Transform root)
        {
            return candidate != null &&
                (root == null || candidate == root || candidate.IsChildOf(root));
        }

        private static void EncapsulateMeshBounds(
            Aircraft aircraft,
            Transform meshTransform,
            Bounds meshBounds,
            ref Bounds aircraftBounds,
            ref bool hasBounds)
        {
            Vector3 minimum = meshBounds.min;
            Vector3 maximum = meshBounds.max;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 meshPoint = new Vector3(
                    (corner & 1) == 0 ? minimum.x : maximum.x,
                    (corner & 2) == 0 ? minimum.y : maximum.y,
                    (corner & 4) == 0 ? minimum.z : maximum.z);
                Vector3 worldPoint = meshTransform.TransformPoint(meshPoint);
                Vector3 aircraftLocalPoint = aircraft.transform.InverseTransformPoint(worldPoint);

                if (float.IsNaN(aircraftLocalPoint.x) || float.IsInfinity(aircraftLocalPoint.x) ||
                        float.IsNaN(aircraftLocalPoint.y) || float.IsInfinity(aircraftLocalPoint.y) ||
                        float.IsNaN(aircraftLocalPoint.z) || float.IsInfinity(aircraftLocalPoint.z))
                    continue;

                if (!hasBounds)
                {
                    aircraftBounds = new Bounds(aircraftLocalPoint, Vector3.zero);
                    hasBounds = true;
                }
                else
                {
                    aircraftBounds.Encapsulate(aircraftLocalPoint);
                }
            }
        }

        private static bool UsesDetailFraming(CinematicShot shot)
        {
            return shot == CinematicShot.CockpitSide ||
                shot == CinematicShot.CockpitFrontQuarter ||
                shot == CinematicShot.EngineShot ||
                shot == CinematicShot.WingShot ||
                shot == CinematicShot.AfterburnerHero;
        }

        private static bool TryGetShotFramingBounds(
            ShotRuntime runtime, out Bounds bounds, out float scale)
        {
            scale = 1f;
            bounds = new Bounds(Vector3.zero, Vector3.zero);
            if (runtime == null || IsFramingExempt(runtime.ActiveShot))
                return false;

            if (UsesDetailFraming(runtime.ActiveShot))
            {
                if (!runtime.HasDetailLocalBounds || runtime.DetailFramingRoot == null)
                    return false;
                bounds = runtime.DetailLocalBounds;
                return true;
            }

            if (!runtime.HasAircraftLocalBounds)
                return false;

            bounds = runtime.AircraftLocalBounds;
            // Portrait shots intentionally allow some of the aircraft to leave the frame.
            // Keep their composition tighter while still preventing extreme empty frames.
            if (runtime.ActiveShot == CinematicShot.CloseSidePortrait ||
                    runtime.ActiveShot == CinematicShot.UndersidePortrait)
                scale = 0.72f;
            return true;
        }

        private static Vector3 ClampAimPointToAircraft(
            ShotRuntime runtime, Vector3 aimPoint)
        {
            if (runtime == null || runtime.ActiveShot == CinematicShot.FormationShot ||
                    UsesDetailFraming(runtime.ActiveShot) || IsFramingExempt(runtime.ActiveShot) ||
                    !runtime.HasAircraftLocalBounds ||
                    runtime.FramingAircraft == null)
                return aimPoint;

            Bounds bounds = runtime.AircraftLocalBounds;
            Vector3 localAim = runtime.FramingAircraft.transform.InverseTransformPoint(aimPoint);
            Vector3 padding = bounds.extents * 0.08f;
            Vector3 minimum = bounds.min - padding;
            Vector3 maximum = bounds.max + padding;
            localAim.x = Mathf.Clamp(localAim.x, minimum.x, maximum.x);
            localAim.y = Mathf.Clamp(localAim.y, minimum.y, maximum.y);
            localAim.z = Mathf.Clamp(localAim.z, minimum.z, maximum.z);
            return runtime.FramingAircraft.transform.TransformPoint(localAim);
        }

        private static Vector3 GetFramingAimPoint(
            CameraTVState state,
            CameraStateManager camera,
            ShotRuntime runtime,
            Vector3 targetPosition,
            float phase)
        {
            if (runtime.HasSmoothedAimOffset)
                return targetPosition + runtime.SmoothedAimOffset;

            Vector3 aimPoint = GetAimWorldPosition(
                state, camera, runtime, targetPosition, runtime.SmoothedHeading, phase);
            Vector3 forward = runtime.SmoothedHeading.sqrMagnitude > 0.001f
                ? Vector3.ProjectOnPlane(runtime.SmoothedHeading, Vector3.up).normalized
                : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            if (right.sqrMagnitude < 0.001f)
                right = Vector3.right;
            aimPoint += forward * runtime.AimForwardOffset +
                right * runtime.AimLateralOffset + Vector3.up * runtime.AimVerticalOffset;
            return ClampAimPointToAircraft(runtime, aimPoint);
        }

        private static void AccumulateProjectedBounds(
            Aircraft aircraft,
            Bounds localBounds,
            float boundsScale,
            Vector3 aimPoint,
            Quaternion viewRotation,
            ref float horizontalExtent,
            ref float verticalExtent,
            ref float depthTowardCamera)
        {
            if (aircraft == null)
                return;

            Vector3 center = localBounds.center;
            Vector3 extents = localBounds.extents * boundsScale;
            Vector3 right = viewRotation * Vector3.right;
            Vector3 up = viewRotation * Vector3.up;
            Vector3 forward = viewRotation * Vector3.forward;

            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 localPoint = center + new Vector3(
                    (corner & 1) == 0 ? -extents.x : extents.x,
                    (corner & 2) == 0 ? -extents.y : extents.y,
                    (corner & 4) == 0 ? -extents.z : extents.z);
                Vector3 worldPoint = aircraft.transform.TransformPoint(localPoint);
                Vector3 delta = worldPoint - aimPoint;
                horizontalExtent = Mathf.Max(horizontalExtent, Mathf.Abs(Vector3.Dot(delta, right)));
                verticalExtent = Mathf.Max(verticalExtent, Mathf.Abs(Vector3.Dot(delta, up)));
                depthTowardCamera = Mathf.Max(
                    depthTowardCamera, Mathf.Max(0f, -Vector3.Dot(delta, forward)));
            }
        }

        private static Vector3 EnforceAircraftFraming(
            CameraTVState state,
            CameraStateManager camera,
            ShotRuntime runtime,
            Vector3 targetPosition,
            Vector3 cameraPosition,
            float phase)
        {
            Bounds localBounds;
            float boundsScale;
            if (camera == null || camera.mainCamera == null ||
                    !TryGetShotFramingBounds(runtime, out localBounds, out boundsScale))
                return cameraPosition;

            Aircraft aircraft = runtime.FramingAircraft;
            if (aircraft == null)
                return cameraPosition;

            Vector3 aimPoint = GetFramingAimPoint(
                state, camera, runtime, targetPosition, phase);
            Vector3 cameraToAim = aimPoint - cameraPosition;
            float currentDistance = cameraToAim.magnitude;
            if (currentDistance < 0.01f)
                return cameraPosition;
            Vector3 viewDirection = cameraToAim / currentDistance;

            float fov = GetShotFieldOfView(state, runtime, phase);
            if (runtime.HasOutputFov && runtime.OutputFov > 0.1f)
                fov = Mathf.Min(fov, runtime.OutputFov);
            fov = Mathf.Clamp(fov, 15f, 100f);

            float aspect = camera.mainCamera.aspect;
            if (aspect < 0.1f || float.IsNaN(aspect) || float.IsInfinity(aspect))
                aspect = 16f / 9f;
            aspect = Mathf.Clamp(aspect, 0.25f, 4f);

            float verticalTangent = Mathf.Max(
                Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), 0.05f);
            float horizontalTangent = Mathf.Max(verticalTangent * aspect, 0.05f);
            Quaternion desiredViewRotation = Quaternion.LookRotation(viewDirection, Vector3.up);

            float requiredDistance = GetRequiredFramingDistance(
                aircraft, localBounds, boundsScale, aimPoint,
                desiredViewRotation, verticalTangent, horizontalTangent);

            // Formation shots frame both aircraft around their shared aim point.
            if (runtime.ActiveShot == CinematicShot.FormationShot &&
                    runtime.HasFormationLocalBounds && runtime.FormationFramingAircraft != null)
            {
                float formationDistance = GetRequiredFramingDistance(
                    runtime.FormationFramingAircraft, runtime.FormationLocalBounds, 1f,
                    aimPoint, desiredViewRotation, verticalTangent, horizontalTangent);
                requiredDistance = Mathf.Max(requiredDistance, formationDistance);
            }

            // The margin accounts for camera roll, manual pan/tilt and slight mesh-bound changes.
            requiredDistance *= 1.14f;
            float correction = requiredDistance - currentDistance;
            float aircraftSize = Mathf.Max(GetTargetSize(state), 1f);

            // Use separate enter/exit thresholds. Without hysteresis, tiny changes in the
            // projected bounds can repeatedly enable and disable the correction near its limit.
            float activationThreshold = Mathf.Max(aircraftSize * 0.06f,
                currentDistance * 0.025f);
            float releaseThreshold = activationThreshold * 0.45f;
            if (!runtime.FramingCorrectionActive)
            {
                if (correction > activationThreshold)
                    runtime.FramingCorrectionActive = true;
            }
            else if (correction < releaseThreshold)
            {
                runtime.FramingCorrectionActive = false;
            }

            float targetCorrection = runtime.FramingCorrectionActive
                ? Mathf.Max(0f, correction)
                : 0f;
            if (!runtime.HasSmoothedFramingCorrection)
            {
                // Start this shot at its required framing distance. Starting from zero
                // would create a visible push/pull after a hard cut, especially with SKIP.
                runtime.SmoothedFramingCorrection = targetCorrection;
                runtime.FramingCorrectionVelocity = 0f;
                runtime.HasSmoothedFramingCorrection = true;
            }

            // Smooth only the additional distance required by framing, not the camera's
            // authored trajectory. Pulling back is relatively quick; returning toward the
            // original path is slower to avoid visible in/out jitter around the threshold.
            float deltaTime = Time.unscaledDeltaTime;
            if (deltaTime <= 0f || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime))
                deltaTime = 1f / 60f;
            deltaTime = Mathf.Clamp(deltaTime, 0.001f, 0.05f);
            // Emergency correction is reserved for severe clipping, not ordinary framing
            // adjustments. Its own hysteresis prevents repeated hard corrections if the
            // projected bounds fluctuate around the emergency threshold.
            float emergencyThreshold = Mathf.Max(aircraftSize * 1.25f,
                currentDistance * 0.75f);
            if (!runtime.FramingEmergencyActive)
            {
                if (correction > emergencyThreshold)
                    runtime.FramingEmergencyActive = true;
            }
            else if (correction < emergencyThreshold * 0.65f)
            {
                runtime.FramingEmergencyActive = false;
            }

            // The correction speed is capped in every case. The audio listener travels with the
            // camera, so a correction that changes by tens of metres within a frame (the former
            // one-frame jump on entering the emergency state) is heard as a pitch glitch. Severe
            // clipping only gets a quicker, but still speed-limited, correction.
            float smoothTime = targetCorrection > runtime.SmoothedFramingCorrection
                ? 0.08f
                : 0.24f;
            float correctionSpeedLimit = Mathf.Max(
                aircraftSize * FramingSpeedLimitPerSize, FramingSpeedLimitMinimum);
            if (runtime.FramingEmergencyActive)
            {
                smoothTime = Mathf.Min(smoothTime, 0.05f);
                correctionSpeedLimit *= FramingEmergencySpeedFactor;
            }
            float smoothedCorrection = Mathf.SmoothDamp(
                runtime.SmoothedFramingCorrection,
                targetCorrection,
                ref runtime.FramingCorrectionVelocity,
                smoothTime,
                correctionSpeedLimit,
                deltaTime);

            if (smoothedCorrection < 0.001f && targetCorrection <= 0.001f)
            {
                smoothedCorrection = 0f;
                runtime.FramingCorrectionVelocity = 0f;
            }
            runtime.SmoothedFramingCorrection = smoothedCorrection;

            // Move backward along the current viewing ray. This preserves the shot's angle and
            // aim point while applying only the smoothed framing offset.
            return cameraPosition - viewDirection * smoothedCorrection;
        }

        private static float GetRequiredFramingDistance(
            Aircraft aircraft,
            Bounds localBounds,
            float boundsScale,
            Vector3 aimPoint,
            Quaternion viewRotation,
            float verticalTangent,
            float horizontalTangent)
        {
            float horizontalExtent = 0f;
            float verticalExtent = 0f;
            float depthTowardCamera = 0f;
            AccumulateProjectedBounds(
                aircraft, localBounds, boundsScale, aimPoint, viewRotation,
                ref horizontalExtent, ref verticalExtent, ref depthTowardCamera);

            return depthTowardCamera + Mathf.Max(
                horizontalExtent / horizontalTangent,
                verticalExtent / verticalTangent);
        }

        private static Vector3 GetAimWorldPosition(
            CameraTVState state,
            CameraStateManager camera,
            ShotRuntime runtime,
            Vector3 targetPosition,
            Vector3 heading,
            float phase)
        {
            Vector3 forward = heading.sqrMagnitude > 0.001f ? heading.normalized :
                Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            if (right.sqrMagnitude < 0.001f)
                right = Vector3.right;
            float size = GetTargetSize(state);
            float p = phase;
            Aircraft aircraft = camera.followingUnit as Aircraft;
            switch (runtime.ActiveShot)
            {
                case CinematicShot.SideTracking:
                        return targetPosition + forward * (size * 0.72f) + Vector3.up * (size * 0.12f);
                case CinematicShot.RearChase:
                        return targetPosition + forward * (size * 0.58f) + Vector3.up * (size * 0.12f);
                case CinematicShot.FrontQuarterTracking:
                        return targetPosition + forward * (size * 0.50f) +
                        right * (runtime.SideSign * size * 0.18f) + Vector3.up * (size * 0.12f);
                case CinematicShot.OverheadTracking:
                        return targetPosition + forward * (size * 0.82f) + Vector3.up * (size * 0.16f);
                case CinematicShot.FullOrbit:

                case CinematicShot.HalfOrbit:
                case CinematicShot.CorkscrewOrbit:
                        return targetPosition + forward * (size * 0.28f) +
                        right * (size * 0.18f * Mathf.Sin(p * Mathf.PI * 2f));
                case CinematicShot.HeadOnPass:
                        return targetPosition + forward * (size * Mathf.Lerp(0.62f, 0.18f, p)) +
                        Vector3.up * (size * 0.12f);
                case CinematicShot.LowAltitudeFlyby:
                        return targetPosition + forward * (size * 0.38f) + Vector3.up * (size * 0.08f);
                case CinematicShot.LateralFlyby:
                        return targetPosition + forward * (size * 0.48f) +
                        right * (runtime.SideSign * size * 0.10f) + Vector3.up * (size * 0.12f);
                case CinematicShot.BankingFollow:
                        return targetPosition + forward * (size * 0.64f) + Vector3.up * (size * 0.10f);
                case CinematicShot.DollyZoom:
                        return targetPosition + forward * (size * 0.30f) + Vector3.up * (size * 0.05f);
                case CinematicShot.LowAngleReveal:
                        return targetPosition + Vector3.up * Mathf.Lerp(size * 0.95f, size * 0.18f, p) +
                        forward * (size * 0.12f);
                case CinematicShot.TelephotoTracking:
                        return targetPosition + forward * (size * 0.64f) + Vector3.up * (size * 0.08f);
                case CinematicShot.CockpitSide:
                        if (aircraft != null && aircraft.cockpit != null)
                        return aircraft.cockpit.transform.position + forward * (size * 0.12f);
                    return targetPosition + forward * (size * 0.25f);
                case CinematicShot.EngineShot:
                        if (runtime.DetailAnchor != null)
                        return runtime.DetailAnchor.position + runtime.DetailAnchor.forward * (size *
                        0.25f);
                    return targetPosition + forward * (size * 0.65f);
                case CinematicShot.WingShot:
                        if (runtime.DetailAnchor != null)
                        return Vector3.Lerp(runtime.DetailAnchor.position, targetPosition, 0.18f);
                    return targetPosition + right * (runtime.SideSign * size * 0.35f);
                case CinematicShot.FormationShot:
                        if (runtime.FormationAircraft != null && !runtime.FormationAircraft.disabled)
                        return (targetPosition + runtime.FormationAircraft.transform.position) * 0.5f;
                    return targetPosition + forward * (size * 0.5f);
                case CinematicShot.WideAngleHero:
                        return targetPosition + forward * (size * 0.30f) + Vector3.up * (size * 0.12f);
                case CinematicShot.RearUndersideHero:
                        return targetPosition + forward * (size * 0.12f) + Vector3.up * (size * 0.24f);
                case CinematicShot.WideScenicTracking:
                        return targetPosition + forward * (size * 0.78f) +
                        right * (runtime.SideSign * size * 0.18f) + Vector3.up * (size * 0.16f);
                case CinematicShot.FovReveal:
                        return targetPosition + forward * (size * 0.34f) + Vector3.up * (size * 0.08f);
                case CinematicShot.AggressiveFrontQuarter:

                        return targetPosition + forward * (size * 0.46f) +
                        right * (runtime.SideSign * size * 0.12f) + Vector3.up * (size * 0.10f);
                case CinematicShot.CloseSidePortrait:
                        return targetPosition + forward * (size * Mathf.Lerp(0.48f, -0.18f, p)) +
                        Vector3.up * (size * 0.12f);
                case CinematicShot.UndersidePortrait:
                        return targetPosition + forward * (size * 0.18f) - Vector3.up * (size * 0.12f);
                case CinematicShot.AfterburnerHero:
                        if (runtime.DetailAnchor != null)
                        return runtime.DetailAnchor.position;
                    return targetPosition - forward * (size * 0.38f) + Vector3.up * (size * 0.08f);
                case CinematicShot.UltraWidePerspective:
                        return targetPosition + forward * (size * 0.22f) + Vector3.up * (size * 0.08f);
                case CinematicShot.DiagonalOrbit:
                        return targetPosition + forward * (size * 0.36f) + Vector3.up * (size * 0.10f);
                case CinematicShot.HighToLowOrbit:
                        return targetPosition + forward * (size * 0.30f) +
                        Vector3.up * (size * Mathf.Lerp(0.95f, 0.12f, p));
                case CinematicShot.ReverseOrbit:
                        return targetPosition + forward * (size * 0.38f) + Vector3.up * (size * 0.10f);
                case CinematicShot.ExtremeTelephoto:
                        return targetPosition + forward * (size * 0.68f) + Vector3.up * (size * 0.10f);
                case CinematicShot.WideToTele:
                        return targetPosition + forward * (size * 0.42f) + Vector3.up * (size * 0.10f);
                case CinematicShot.DutchOrbit:
                        return targetPosition + forward * (size * 0.34f) + Vector3.up * (size * 0.12f);
                case CinematicShot.DelayedPan:
                        return targetPosition + forward * (size * 0.80f) +
                        right * (runtime.SideSign * size * 0.16f) + Vector3.up * (size * 0.10f);
                case CinematicShot.GroundBackdropPass:
                        return targetPosition + forward * (size * 0.15f);
                case CinematicShot.RearNozzleTelephoto:
                case CinematicShot.QuarterNozzleTelephoto:
                case CinematicShot.NozzleWideClose:
                        if (runtime.DetailAnchor != null)
                        return runtime.DetailAnchor.position;
                    return targetPosition - forward * (size * 0.40f);
                case CinematicShot.CockpitFrontQuarter:
                        if (aircraft != null && aircraft.cockpit != null)
                        return aircraft.cockpit.transform.position + forward * (size * 0.04f);
                    return targetPosition + forward * (size * 0.22f);
                case CinematicShot.CockpitOverShoulder:
                        if (aircraft != null && aircraft.cockpit != null)
                        return aircraft.cockpit.transform.position + forward * (size * 0.55f);
                    return targetPosition + forward * (size * 0.70f);
                case CinematicShot.WingtipLookBack:
                        {
                        Vector3 wingPoint = runtime.DetailAnchor != null
                            ? runtime.DetailAnchor.position
                            : targetPosition + right * (runtime.SideSign * size * 0.45f);
                        return Vector3.Lerp(wingPoint, targetPosition - forward * (size * 0.30f), 0.65f);
                    }
                case CinematicShot.TailQuarterPortrait:
                        return targetPosition - forward * (size * 0.22f) + Vector3.up * (size * 0.18f);
                case CinematicShot.FrontUndersideSweep:
                        return targetPosition + forward * (size * 0.30f) - Vector3.up * (size * 0.04f);
                case CinematicShot.HighRearChase:
                        return targetPosition + forward * (size * 0.70f) - Vector3.up * (size * 0.10f);
                case CinematicShot.LowFrontRise:
                        return targetPosition + forward * (size * 0.35f) + Vector3.up * (size * 0.06f);
                case CinematicShot.SideTelephoto:
                        return targetPosition + forward * (size * 0.30f) + Vector3.up * (size * 0.08f);
                case CinematicShot.HeadOnTelephoto:
                        return targetPosition + forward * (size * 0.20f) + Vector3.up * (size * 0.06f);
                case CinematicShot.OverheadOrbit:
                        return targetPosition + forward * (size * 0.20f);
                case CinematicShot.UnderbellyOrbit:
                        return targetPosition + forward * (size * 0.20f) + Vector3.up * (size * 0.04f);
                case CinematicShot.CraneRise:
                        return targetPosition + forward * (size * 0.30f) + Vector3.up * (size * 0.08f);
                case CinematicShot.FrontDollyIn:
                        return targetPosition + forward * (size * 0.40f) + Vector3.up * (size * 0.08f);
                case CinematicShot.SidePullBack:
                        return targetPosition + forward * (size * 0.25f) + Vector3.up * (size * 0.08f);
                case CinematicShot.RearSweep:
                        return targetPosition + forward * (size * 0.50f) + Vector3.up * (size * 0.10f);
                case CinematicShot.NoseSweep:
                        return targetPosition + forward * (size * 0.30f) + Vector3.up * (size * 0.08f);
                case CinematicShot.SideGlide:
                        return targetPosition + forward * (size * 0.10f) + Vector3.up * (size * 0.08f);
                case CinematicShot.DutchRearChase:
                        return targetPosition + forward * (size * 0.40f) + Vector3.up * (size * 0.10f);
                case CinematicShot.DutchFrontLow:
                        return targetPosition + forward * (size * 0.30f) - Vector3.up * (size * 0.02f);
                case CinematicShot.LowRearCenter:
                        return targetPosition + forward * (size * 0.20f) + Vector3.up * (size * 0.10f);
                case CinematicShot.HighFrontQuarter:
                        return targetPosition + forward * (size * 0.18f) - Vector3.up * (size * 0.02f);
                case CinematicShot.TeleOrbit:
                        return targetPosition + forward * (size * 0.28f) + Vector3.up * (size * 0.08f);
                default:
                        return targetPosition;
            }
        }
        private static void ApplyCinematicAimAndEffects(
            CameraTVState state, CameraStateManager camera, ShotRuntime runtime)
        {
            Vector3 targetPosition = camera.followingRB.transform.position;
            Vector3 desiredAimPoint = GetAimWorldPosition(
                state,
                camera,
                runtime,
                targetPosition,
                runtime.SmoothedHeading,
                GetShotPhase(runtime, runtime.ShotElapsed));
            Vector3 aimForward = runtime.SmoothedHeading.sqrMagnitude > 0.001f
            ? Vector3.ProjectOnPlane(runtime.SmoothedHeading, Vector3.up).normalized
            : Vector3.forward;

            Vector3 aimRight = Vector3.Cross(Vector3.up, aimForward).normalized;
            if (aimRight.sqrMagnitude < 0.001f)
                aimRight = Vector3.right;
            desiredAimPoint += aimForward * runtime.AimForwardOffset +
                aimRight * runtime.AimLateralOffset +
                Vector3.up * runtime.AimVerticalOffset;
            desiredAimPoint = ClampAimPointToAircraft(runtime, desiredAimPoint);
            Vector3 desiredAimOffset = desiredAimPoint - targetPosition;
            if (!runtime.HasSmoothedAimOffset)
            {
                runtime.SmoothedAimOffset = desiredAimOffset;
                runtime.AimOffsetVelocity = Vector3.zero;
                runtime.HasSmoothedAimOffset = true;
            }
            runtime.SmoothedAimOffset = Vector3.SmoothDamp(
                runtime.SmoothedAimOffset,
                desiredAimOffset,
                ref runtime.AimOffsetVelocity,
                GetAimSmoothTime(runtime.ActiveShot),
                10000f,
                Time.unscaledDeltaTime);
            Vector3 aimPoint = targetPosition + runtime.SmoothedAimOffset;
            Vector3 aimDirection = aimPoint - camera.transform.position;
            if (aimDirection.sqrMagnitude > 0.01f)
            {
                Quaternion desiredRotation = Quaternion.LookRotation(aimDirection.normalized,
                    Vector3.up);
                if (!runtime.HasSmoothedAimRotation)
                {
                    runtime.SmoothedAimRotation = desiredRotation;
                    runtime.HasSmoothedAimRotation = true;
                }
                float rotationBlend = 1f - Mathf.Exp(-Time.unscaledDeltaTime /
                    GetAimSmoothTime(runtime.ActiveShot));
                runtime.SmoothedAimRotation = Quaternion.Slerp(
                    runtime.SmoothedAimRotation, desiredRotation, rotationBlend);
                Quaternion finalRotation = runtime.SmoothedAimRotation;

                // CameraTVState continues processing the game's native Pan View / Tilt View
                // bindings. The original implementation overwrote that result every frame
                // with the authored shot rotation, making those controls appear unresponsive.
                // Layer the native, already-smoothed input on top of the cinematic aim instead.
                Vector2 manualPanTilt = GetManualPanTiltOffset(state);
                finalRotation *= Quaternion.Euler(
                    manualPanTilt.y,
                    manualPanTilt.x,
                    0f);
                camera.transform.rotation = finalRotation;
            }
            // The roll multiplier is sampled once per shot, just like FOV and ZOOM.
                        float targetRoll = GetShotRollAngle(runtime, camera) * runtime.RollMultiplier;
            if (runtime.FirstEffectFrame)
            {
                // Hard cut: the new shot starts at its own roll instead of rolling in from level.
                runtime.SmoothedRollAngle = targetRoll;
                runtime.RollVelocity = 0f;
            }
            runtime.SmoothedRollAngle = Mathf.SmoothDampAngle(
                runtime.SmoothedRollAngle,
                targetRoll,
                ref runtime.RollVelocity,
                0.42f,
                180f,
                Time.unscaledDeltaTime);
            camera.transform.rotation *= Quaternion.AngleAxis(runtime.SmoothedRollAngle,
                Vector3.forward);
            if (camera.mainCamera != null)
            {
                float phase = GetShotPhase(runtime, runtime.ShotElapsed);
                float targetFov = GetShotFieldOfView(state, runtime, phase);
                runtime.OutputFov = targetFov;
                runtime.HasOutputFov = true;
                camera.mainCamera.fieldOfView = targetFov;
            }
            runtime.FirstEffectFrame = false;
        }
        private static float GetShotRollAngle(ShotRuntime runtime, CameraStateManager
            camera)
        {
            float p = GetShotPhase(runtime, runtime.ShotElapsed);
            float roll = runtime.RollBaseAngle +
                Mathf.Sin(p * Mathf.PI * 2f * runtime.RollWaveFrequency) *
                runtime.RollWaveAmplitude;
            switch (runtime.ActiveShot)
            {
                case CinematicShot.DutchOrbit:
                        roll = Mathf.Lerp(runtime.RollStartAngle, runtime.RollEndAngle, p) +
                        Mathf.Sin(p * Mathf.PI) * 3f;
                    break;
                case CinematicShot.DiagonalOrbit:
                        roll += Mathf.Sin(p * Mathf.PI * 2f) * 10f * runtime.SideSign;
                    break;
                case CinematicShot.HighToLowOrbit:
                        roll += Mathf.Lerp(-7f, 8f, p);
                    break;
                case CinematicShot.ReverseOrbit:
                        roll += Mathf.Sin(p * Mathf.PI * 2f) * 6f * runtime.SideSign;
                    break;
                case CinematicShot.AfterburnerHero:
                        roll += Mathf.Sin(p * Mathf.PI) * 4f * runtime.SideSign;
                    break;
                case CinematicShot.BankingFollow:
                        if (camera != null && camera.followingRB != null)
                    {
                        Vector3 forward = runtime.SmoothedHeading.sqrMagnitude > 0.001f

                        ? runtime.SmoothedHeading
                        : camera.followingRB.transform.forward;
                        float bank = Vector3.SignedAngle(
                            Vector3.up, camera.followingRB.transform.up, forward);
                        bank = Mathf.Clamp(bank * 0.22f, -10f, 10f);
                        runtime.SmoothedBankAngle = Mathf.SmoothDampAngle(
                            runtime.SmoothedBankAngle,
                            bank,
                            ref runtime.BankAngleVelocity,
                            0.85f,
                            float.MaxValue,
                            Time.unscaledDeltaTime);
                        roll += runtime.SmoothedBankAngle;
                    }
                    break;
                            case CinematicShot.DutchRearChase:
                        roll = Mathf.Lerp(-14f, 14f, p) * runtime.SideSign +
                        Mathf.Sin(p * Mathf.PI) * 3f;
                    break;
                case CinematicShot.DutchFrontLow:
                        roll = Mathf.Lerp(15f, -11f, p) * runtime.SideSign +
                        Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
            }
            return Mathf.Clamp(roll, -35f, 35f);
        }
        private static Vector3 ApplyShotZoom(
            Vector3 targetPosition,
            Vector3 cameraPosition,
            ShotRuntime runtime,
            float phase,
            float aircraftSize)
        {
            float authoredZoom = GetShotZoom(runtime.ActiveShot, phase);
            float requestedZoom = Mathf.Max(
                0f,
                (authoredZoom + runtime.ZoomRandomOffset) * runtime.ZoomMultiplier);

            Vector3 offset = cameraPosition - targetPosition;
            float currentDistance = offset.magnitude;

            // Do not let a large user multiplier collapse the camera position onto the
            // aircraft centre. Previously Clamp01() allowed zoom == 1, after which the
            // clearance check had lost the original camera direction and pushed the rig
            // to its fallback point (often perceived as a snap beside the cockpit).
            // Cap the push-in at the closest distance permitted by the same clearance
            // rule used after this method. Extra ZOOM therefore saturates smoothly rather
            // than teleporting the camera to an arbitrary fallback direction.
            float minimumDistance = GetMinimumCameraDistance(aircraftSize);
            float maximumSafeZoom = currentDistance > minimumDistance
                ? 1f - (minimumDistance / currentDistance)
                : 0f;
            float zoom = Mathf.Clamp(requestedZoom, 0f, maximumSafeZoom);

            // Zoom is a physical push-in along the existing camera-to-aircraft line,
            // not a FOV change. This preserves the shot's lens perspective and direction.
            return targetPosition + offset * (1f - zoom);
        }
        private static float GetShotZoom(CinematicShot shot, float phase)
        {
            switch (shot)
            {
                case CinematicShot.CockpitSide: return Mathf.Lerp(0.28f, 0.42f, phase);
                case CinematicShot.EngineShot: return Mathf.Lerp(0.22f, 0.36f, phase);
                case CinematicShot.WingShot: return Mathf.Lerp(0.24f, 0.38f, phase);
                case CinematicShot.AggressiveFrontQuarter: return Mathf.Lerp(0.25f, 0.40f,
                    phase);
                case CinematicShot.CloseSidePortrait: return Mathf.Lerp(0.30f, 0.48f, phase);
                case CinematicShot.UndersidePortrait: return Mathf.Lerp(0.20f, 0.34f, phase);
                case CinematicShot.AfterburnerHero: return Mathf.Lerp(0.28f, 0.46f, phase);

                case CinematicShot.UltraWidePerspective: return Mathf.Lerp(0.08f, 0.18f, phase);
                case CinematicShot.ExtremeTelephoto: return Mathf.Lerp(0.02f, 0.10f, phase);
                case CinematicShot.WideToTele: return Mathf.Lerp(0.12f, 0.30f, phase);
                case CinematicShot.FovReveal: return Mathf.Lerp(0.08f, 0.32f, phase);
                case CinematicShot.DollyZoom: return Mathf.Lerp(0.08f, 0.16f, phase);
                case CinematicShot.FullOrbit: return Mathf.Lerp(0.10f, 0.22f, phase);
                case CinematicShot.HalfOrbit: return Mathf.Lerp(0.10f, 0.22f, phase);
                case CinematicShot.DiagonalOrbit: return Mathf.Lerp(0.18f, 0.30f, phase);
                case CinematicShot.HighToLowOrbit: return Mathf.Lerp(0.10f, 0.24f, phase);
                case CinematicShot.ReverseOrbit: return Mathf.Lerp(0.14f, 0.28f, phase);
                case CinematicShot.DutchOrbit: return Mathf.Lerp(0.18f, 0.30f, phase);
                case CinematicShot.DelayedPan: return Mathf.Lerp(0.14f, 0.26f, phase);
                case CinematicShot.SideTracking: return Mathf.Lerp(0.16f, 0.28f, phase);
                case CinematicShot.RearChase: return Mathf.Lerp(0.18f, 0.30f, phase);
                case CinematicShot.FrontQuarterTracking: return Mathf.Lerp(0.18f, 0.30f, phase);
                case CinematicShot.BankingFollow: return Mathf.Lerp(0.16f, 0.28f, phase);
                case CinematicShot.LowAngleReveal: return Mathf.Lerp(0.12f, 0.24f, phase);
                case CinematicShot.TelephotoTracking: return Mathf.Lerp(0.04f, 0.12f, phase);
                case CinematicShot.WideAngleHero: return Mathf.Lerp(0.05f, 0.16f, phase);
                case CinematicShot.RearUndersideHero: return Mathf.Lerp(0.12f, 0.24f, phase);
                case CinematicShot.WideScenicTracking: return Mathf.Lerp(0.00f, 0.10f, phase);
                case CinematicShot.OverheadTracking: return Mathf.Lerp(0.02f, 0.12f, phase);
                case CinematicShot.FormationShot: return Mathf.Lerp(0.00f, 0.08f, phase);
                case CinematicShot.HeadOnPass: return Mathf.Lerp(0.02f, 0.12f, phase);
                case CinematicShot.LowAltitudeFlyby: return Mathf.Lerp(0.08f, 0.20f, phase);
                case CinematicShot.LateralFlyby: return Mathf.Lerp(0.04f, 0.14f, phase);
                case CinematicShot.CorkscrewOrbit: return Mathf.Lerp(0.10f, 0.22f, phase);
                case CinematicShot.GroundBackdropPass: return Mathf.Lerp(0.03f, 0.10f, phase);
                case CinematicShot.RearNozzleTelephoto:
                case CinematicShot.QuarterNozzleTelephoto:
                case CinematicShot.NozzleWideClose:
                case CinematicShot.CockpitOverShoulder:
                case CinematicShot.WingtipLookBack:
                case CinematicShot.SideTelephoto:
                case CinematicShot.HeadOnTelephoto:
                case CinematicShot.FrontDollyIn:
                case CinematicShot.SidePullBack:
                case CinematicShot.TeleOrbit:
                        return 0f;
                case CinematicShot.CockpitFrontQuarter: return Mathf.Lerp(0.10f, 0.20f, phase);
                case CinematicShot.TailQuarterPortrait: return Mathf.Lerp(0.12f, 0.22f, phase);
                case CinematicShot.FrontUndersideSweep: return Mathf.Lerp(0.10f, 0.20f, phase);
                case CinematicShot.HighRearChase: return Mathf.Lerp(0.05f, 0.12f, phase);
                case CinematicShot.LowFrontRise: return Mathf.Lerp(0.10f, 0.22f, phase);
                case CinematicShot.OverheadOrbit: return Mathf.Lerp(0.04f, 0.10f, phase);
                case CinematicShot.UnderbellyOrbit: return Mathf.Lerp(0.08f, 0.16f, phase);
                case CinematicShot.CraneRise: return Mathf.Lerp(0.10f, 0.20f, phase);
                case CinematicShot.RearSweep: return Mathf.Lerp(0.10f, 0.20f, phase);
                case CinematicShot.NoseSweep: return Mathf.Lerp(0.08f, 0.16f, phase);
                case CinematicShot.SideGlide: return Mathf.Lerp(0.08f, 0.16f, phase);
                case CinematicShot.DutchRearChase: return Mathf.Lerp(0.12f, 0.22f, phase);
                case CinematicShot.DutchFrontLow: return Mathf.Lerp(0.10f, 0.20f, phase);
                case CinematicShot.LowRearCenter: return Mathf.Lerp(0.08f, 0.16f, phase);
                case CinematicShot.HighFrontQuarter: return Mathf.Lerp(0.10f, 0.20f, phase);
                default: return 0.10f;
            }
        }
        private static float GetMinimumCameraDistance(float aircraftSize)
        {
            // Preserve the original aircraft-size-aware clearance at the default 1.0 setting,
            // while letting the player scale it down or up with the Configuration Manager slider.
            float originalClearance = Mathf.Max(aircraftSize * 0.82f, 8f);
            float multiplier = CinemaCinematicCameraModePlugin.MinimumCameraDistanceMultiplier != null
                ? Mathf.Clamp(CinemaCinematicCameraModePlugin.MinimumCameraDistanceMultiplier.Value, 0.1f, 2f)
                : 1f;
            return Mathf.Max(originalClearance * multiplier, 0.5f);
        }

        private static Vector3 EnforceAircraftCameraClearance(
            Vector3 targetPosition, Vector3 cameraPosition, float aircraftSize)
        {
            // Keep the virtual camera outside the aircraft's central body volume.
            // Apart from avoiding geometry clipping, this prevents the 3D audio listener
            // from briefly entering the aircraft and producing a one-frame engine blast.
            float minimumDistance = GetMinimumCameraDistance(aircraftSize);
            Vector3 offset = cameraPosition - targetPosition;
            float distance = offset.magnitude;
            if (distance < minimumDistance)
            {
                Vector3 direction = distance > 0.001f ? offset / distance : Vector3.back;
                cameraPosition = targetPosition + direction * minimumDistance;
            }
            return cameraPosition;
        }

        private static float GetShotFieldOfView(
            CameraTVState state, ShotRuntime runtime, float phase)
        {
            float p = phase;
            float fov;
            switch (runtime.ActiveShot)
            {
                case CinematicShot.SideTracking:
                        fov = Mathf.Lerp(41f, 34f, p) + Mathf.Sin(p * Mathf.PI) * 2.0f;
                    break;
                case CinematicShot.RearChase:
                        fov = Mathf.Lerp(38f, 32f, p) + Mathf.Sin(p * Mathf.PI) * 1.2f;
                    break;
                case CinematicShot.FrontQuarterTracking:
                        fov = Mathf.Lerp(40f, 33f, p) + Mathf.Sin(p * Mathf.PI) * 1.5f;
                    break;
                case CinematicShot.OverheadTracking:
                        fov = Mathf.Lerp(43f, 36f, p);
                    break;
                case CinematicShot.FullOrbit:
                        fov = Mathf.Lerp(38f, 32f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.HalfOrbit:
                        fov = Mathf.Lerp(39f, 33f, p);
                    break;
                case CinematicShot.CorkscrewOrbit:
                        fov = Mathf.Lerp(42f, 35f, p) + Mathf.Sin(p * Mathf.PI) * 1.5f;
                    break;
                case CinematicShot.HeadOnPass:
                        fov = Mathf.Lerp(50f, 70f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.LowAltitudeFlyby:
                        fov = Mathf.Lerp(46f, 38f, p);
                    break;
                case CinematicShot.LateralFlyby:
                        fov = Mathf.Lerp(55f, 71f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.BankingFollow:
                        fov = Mathf.Lerp(40f, 34f, p);
                    break;
                case CinematicShot.DollyZoom:
                        {
                        float size = GetTargetSize(state);
                        float distance = Mathf.Lerp(size * 4.8f, size * 2.1f, p);
                        float referenceDistance = size * 4.8f;
                        const float baseFov = 25f;
                        float tangent = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad);
                        fov = 2f * Mathf.Atan(tangent * referenceDistance / distance) * Mathf.Rad2Deg;

                        break;
                    }
                case CinematicShot.LowAngleReveal:
                        fov = Mathf.Lerp(49f, 36f, p);
                    break;
                case CinematicShot.TelephotoTracking:
                        fov = Mathf.Lerp(28f, 24f, p) + Mathf.Sin(p * Mathf.PI) * 1.0f;
                    break;
                case CinematicShot.CockpitSide:
                        fov = Mathf.Lerp(40f, 32f, p);
                    break;
                case CinematicShot.EngineShot:
                        fov = Mathf.Lerp(34f, 39f, p);
                    break;
                case CinematicShot.WingShot:
                        fov = Mathf.Lerp(38f, 32f, p);
                    break;
                case CinematicShot.FormationShot:
                        fov = Mathf.Lerp(49f, 42f, p);
                    break;
                case CinematicShot.WideAngleHero:
                        fov = Mathf.Lerp(64f, 77f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.RearUndersideHero:
                        fov = Mathf.Lerp(55f, 69f, p) + Mathf.Sin(p * Mathf.PI) * 1.5f;
                    break;
                case CinematicShot.WideScenicTracking:
                        fov = Mathf.Lerp(60f, 73f, p);
                    break;
                case CinematicShot.FovReveal:
                        fov = Mathf.Lerp(25f, 72f, p) + Mathf.Sin(p * Mathf.PI) * 3f;
                    break;
                case CinematicShot.AggressiveFrontQuarter:
                        fov = Mathf.Lerp(69f, 82f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.CloseSidePortrait:
                        fov = Mathf.Lerp(46f, 58f, p);
                    break;
                case CinematicShot.UndersidePortrait:
                        fov = Mathf.Lerp(58f, 72f, p);
                    break;
                case CinematicShot.AfterburnerHero:
                        fov = Mathf.Lerp(34f, 55f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.UltraWidePerspective:
                        fov = Mathf.Lerp(89f, 96f, p);
                    break;
                case CinematicShot.DiagonalOrbit:

                        fov = Mathf.Lerp(48f, 64f, p) + Mathf.Sin(p * Mathf.PI) * 2f;
                    break;
                case CinematicShot.HighToLowOrbit:
                        fov = Mathf.Lerp(42f, 56f, p);
                    break;
                case CinematicShot.ReverseOrbit:
                        fov = Mathf.Lerp(48f, 36f, p);
                    break;
                case CinematicShot.ExtremeTelephoto:
                        fov = Mathf.Lerp(14f, 24f, p) + Mathf.Sin(p * Mathf.PI) * 1.2f;
                    break;
                case CinematicShot.WideToTele:
                        fov = Mathf.Lerp(84f, 31f, p);
                    break;
                case CinematicShot.DutchOrbit:
                        fov = Mathf.Lerp(54f, 70f, p);
                    break;
                case CinematicShot.DelayedPan:
                        fov = Mathf.Lerp(45f, 52f, p) + Mathf.Sin(p * Mathf.PI) * 1.5f;
                    break;
                case CinematicShot.GroundBackdropPass:
                        fov = Mathf.Lerp(44f, 38f, p);
                    break;
                case CinematicShot.RearNozzleTelephoto:
                        fov = Mathf.Lerp(14f, 20f, p) + Mathf.Sin(p * Mathf.PI) * 0.8f;
                    break;
                case CinematicShot.QuarterNozzleTelephoto:
                        fov = Mathf.Lerp(19f, 12.5f, p);
                    break;
                case CinematicShot.CockpitFrontQuarter:
                        fov = Mathf.Lerp(44f, 52f, p);
                    break;
                case CinematicShot.CockpitOverShoulder:
                        fov = Mathf.Lerp(66f, 74f, p);
                    break;
                case CinematicShot.WingtipLookBack:
                        fov = Mathf.Lerp(56f, 66f, p);
                    break;
                case CinematicShot.TailQuarterPortrait:
                        fov = Mathf.Lerp(46f, 56f, p);
                    break;
                case CinematicShot.FrontUndersideSweep:
                        fov = Mathf.Lerp(62f, 74f, p);
                    break;
                case CinematicShot.HighRearChase:
                        fov = Mathf.Lerp(48f, 40f, p);
                    break;
                case CinematicShot.LowFrontRise:
                        fov = Mathf.Lerp(54f, 44f, p);
                    break;
                case CinematicShot.SideTelephoto:
                        fov = Mathf.Lerp(17f, 22f, p);
                    break;
                case CinematicShot.HeadOnTelephoto:
                        fov = Mathf.Lerp(18f, 24f, p);
                    break;
                case CinematicShot.OverheadOrbit:
                        fov = Mathf.Lerp(42f, 48f, p);
                    break;
                case CinematicShot.UnderbellyOrbit:
                        fov = Mathf.Lerp(56f, 62f, p);
                    break;
                case CinematicShot.CraneRise:
                        fov = Mathf.Lerp(44f, 40f, p);
                    break;
                case CinematicShot.FrontDollyIn:
                        fov = Mathf.Lerp(36f, 33f, p);
                    break;
                case CinematicShot.SidePullBack:
                        fov = Mathf.Lerp(40f, 36f, p);
                    break;
                case CinematicShot.RearSweep:
                        fov = Mathf.Lerp(40f, 34f, p);
                    break;
                case CinematicShot.NoseSweep:
                        fov = Mathf.Lerp(46f, 54f, p);
                    break;
                case CinematicShot.SideGlide:
                        fov = Mathf.Lerp(34f, 38f, p);
                    break;
                case CinematicShot.DutchRearChase:
                        fov = Mathf.Lerp(44f, 50f, p);
                    break;
                case CinematicShot.DutchFrontLow:
                        fov = Mathf.Lerp(58f, 66f, p);
                    break;
                case CinematicShot.LowRearCenter:
                        fov = Mathf.Lerp(66f, 78f, p);
                    break;
                case CinematicShot.HighFrontQuarter:
                        fov = Mathf.Lerp(52f, 60f, p);
                    break;
                case CinematicShot.NozzleWideClose:
                        fov = Mathf.Lerp(62f, 72f, p);
                    break;
                case CinematicShot.TeleOrbit:
                        fov = Mathf.Lerp(21f, 18f, p) + Mathf.Sin(p * Mathf.PI) * 1f;
                    break;
                default:
                        fov = 40f;
                    break;
            }
            // Preserve the authored shot profile and its randomized variation. The game's
            // FOV adjustment is read every frame, so user changes remain live during a shot.
            fov += runtime.FovRandomOffset;
            if (FovAdjustmentField != null)
                fov += (float)FovAdjustmentField.GetValue(state);

            // The multiplier is selected once at shot start and is never accumulated from
            // camera.mainCamera.fieldOfView, which this plugin itself updates every frame.
            fov *= runtime.FovMultiplier;
            return Mathf.Clamp(fov, 5f, 100f);
        }
        private static float GetShotPhase(ShotRuntime runtime, float elapsed)
        {
            if (runtime.ShotDuration <= 0.001f)
                return 1f;

            float t = Mathf.Clamp01(elapsed / runtime.ShotDuration);
            switch (runtime.SpeedCurve)
            {
                // The original balanced acceleration/deceleration profile.
                case CameraSpeedCurve.SmoothStep:
                    return SmoothStep(t);

                // Starts moving immediately, then progressively eases into the end pose.
                case CameraSpeedCurve.FastStart:
                    return 1f - (1f - t) * (1f - t) * (1f - t);

                // Holds back at the beginning, then accelerates sharply into the end pose.
                case CameraSpeedCurve.FastEnd:
                    return t * t * t;

                // Constant progress along the trajectory, with no easing at either end.
                case CameraSpeedCurve.Constant:
                    return t;

                default:
                    return SmoothStep(t);
            }
        }
        private static float GetShotDuration(CinematicShot shot)
        {
            switch (shot)
            {
                case CinematicShot.FullOrbit:
                        return UnityEngine.Random.Range(14f, 18f);

                case CinematicShot.HalfOrbit:
                        return UnityEngine.Random.Range(12f, 15f);
                case CinematicShot.CorkscrewOrbit:
                        return UnityEngine.Random.Range(14f, 17f);
                case CinematicShot.HeadOnPass:
                case CinematicShot.LateralFlyby:
                        return UnityEngine.Random.Range(9f, 12f);
                case CinematicShot.DollyZoom:
                        return UnityEngine.Random.Range(14f, 18f);
                case CinematicShot.TelephotoTracking:
                        return UnityEngine.Random.Range(14f, 18f);
                case CinematicShot.CockpitSide:
                case CinematicShot.WingShot:
                        return UnityEngine.Random.Range(10f, 14f);
                case CinematicShot.EngineShot:
                        return UnityEngine.Random.Range(9f, 13f);
                case CinematicShot.FormationShot:
                        return UnityEngine.Random.Range(12f, 16f);
                case CinematicShot.WideAngleHero:
                        return UnityEngine.Random.Range(12f, 15f);
                case CinematicShot.RearUndersideHero:
                        return UnityEngine.Random.Range(10f, 14f);
                case CinematicShot.WideScenicTracking:
                        return UnityEngine.Random.Range(14f, 18f);
                case CinematicShot.FovReveal:
                        return UnityEngine.Random.Range(13f, 17f);
                case CinematicShot.AggressiveFrontQuarter:
                case CinematicShot.CloseSidePortrait:
                case CinematicShot.UndersidePortrait:
                        return UnityEngine.Random.Range(11f, 15f);
                case CinematicShot.AfterburnerHero:
                        return UnityEngine.Random.Range(10f, 14f);
                case CinematicShot.UltraWidePerspective:
                        return UnityEngine.Random.Range(11f, 14f);
                case CinematicShot.DiagonalOrbit:
                case CinematicShot.HighToLowOrbit:
                case CinematicShot.ReverseOrbit:
                case CinematicShot.DutchOrbit:
                        return UnityEngine.Random.Range(13f, 17f);
                case CinematicShot.ExtremeTelephoto:
                case CinematicShot.WideToTele:
                        return UnityEngine.Random.Range(14f, 18f);
                case CinematicShot.DelayedPan:
                        return UnityEngine.Random.Range(12f, 16f);
                case CinematicShot.OverheadTracking:
                        return UnityEngine.Random.Range(13f, 16f);
                case CinematicShot.GroundBackdropPass:
                case CinematicShot.CraneRise:
                case CinematicShot.FrontDollyIn:
                case CinematicShot.SidePullBack:
                case CinematicShot.RearSweep:
                        return UnityEngine.Random.Range(12f, 15f);
                case CinematicShot.RearNozzleTelephoto:
                case CinematicShot.QuarterNozzleTelephoto:
                case CinematicShot.NozzleWideClose:
                case CinematicShot.CockpitFrontQuarter:
                case CinematicShot.CockpitOverShoulder:
                case CinematicShot.WingtipLookBack:
                case CinematicShot.LowRearCenter:
                case CinematicShot.NoseSweep:
                case CinematicShot.LowFrontRise:
                        return UnityEngine.Random.Range(10f, 13f);
                case CinematicShot.TailQuarterPortrait:
                case CinematicShot.FrontUndersideSweep:
                case CinematicShot.DutchRearChase:
                case CinematicShot.DutchFrontLow:
                case CinematicShot.HighFrontQuarter:
                        return UnityEngine.Random.Range(11f, 14f);
                case CinematicShot.HighRearChase:
                case CinematicShot.UnderbellyOrbit:
                case CinematicShot.SideGlide:
                        return UnityEngine.Random.Range(13f, 16f);
                case CinematicShot.OverheadOrbit:
                        return UnityEngine.Random.Range(14f, 17f);
                case CinematicShot.HeadOnTelephoto:
                        return UnityEngine.Random.Range(13f, 17f);
                case CinematicShot.SideTelephoto:
                case CinematicShot.TeleOrbit:
                        return UnityEngine.Random.Range(14f, 18f);
                default:
                        return UnityEngine.Random.Range(12f, 16f);

            }
        }
        private static float GetOrbitSweep(CinematicShot shot)
        {
            // The earlier preference for restrained camera motion remains in force:
            // no orbit-style shot rotates more than 180 degrees.
            if (shot == CinematicShot.FullOrbit)
                return UnityEngine.Random.Range(165f, 180f);
            if (shot == CinematicShot.HalfOrbit)
                return UnityEngine.Random.Range(125f, 155f);
            if (shot == CinematicShot.CorkscrewOrbit)
                return UnityEngine.Random.Range(145f, 175f);
            if (shot == CinematicShot.DiagonalOrbit)
                return UnityEngine.Random.Range(105f, 145f);
            if (shot == CinematicShot.HighToLowOrbit)
                return UnityEngine.Random.Range(115f, 155f);
            if (shot == CinematicShot.ReverseOrbit)
                return -UnityEngine.Random.Range(125f, 165f);
            if (shot == CinematicShot.DutchOrbit)
                return UnityEngine.Random.Range(105f, 145f);
            if (shot == CinematicShot.OverheadOrbit)
                return UnityEngine.Random.Range(100f, 140f);
            if (shot == CinematicShot.UnderbellyOrbit)
                return UnityEngine.Random.Range(110f, 150f);
            if (shot == CinematicShot.TeleOrbit)
                return UnityEngine.Random.Range(65f, 95f);
            return UnityEngine.Random.Range(145f, 175f);
        }
        private static float GetCameraOffsetSmoothTime(CinematicShot shot)
        {
            switch (shot)
            {
                case CinematicShot.FullOrbit:
                case CinematicShot.HalfOrbit:
                case CinematicShot.CorkscrewOrbit:
                        return 0.95f;
                case CinematicShot.DollyZoom:
                        return 0.90f;
                case CinematicShot.TelephotoTracking:
                        return 0.78f;
                case CinematicShot.CockpitSide:
                case CinematicShot.EngineShot:
                case CinematicShot.WingShot:
                        return 0.62f;
                case CinematicShot.FormationShot:
                        return 0.85f;
                case CinematicShot.WideAngleHero:
                case CinematicShot.RearUndersideHero:
                case CinematicShot.FovReveal:
                        return 0.72f;
                case CinematicShot.WideScenicTracking:
                        return 0.90f;

                case CinematicShot.DiagonalOrbit:
                case CinematicShot.HighToLowOrbit:
                case CinematicShot.ReverseOrbit:
                case CinematicShot.DutchOrbit:
                        return 0.88f;
                case CinematicShot.ExtremeTelephoto:
                case CinematicShot.WideToTele:
                        return 0.92f;
                case CinematicShot.DelayedPan:
                        return 1.05f;
                case CinematicShot.AggressiveFrontQuarter:
                case CinematicShot.CloseSidePortrait:
                case CinematicShot.UndersidePortrait:
                case CinematicShot.AfterburnerHero:
                case CinematicShot.UltraWidePerspective:
                        return 0.62f;
                case CinematicShot.RearNozzleTelephoto:
                case CinematicShot.QuarterNozzleTelephoto:
                case CinematicShot.SideTelephoto:
                case CinematicShot.HeadOnTelephoto:
                case CinematicShot.TeleOrbit:
                        return 0.92f;
                case CinematicShot.OverheadOrbit:
                case CinematicShot.UnderbellyOrbit:
                        return 0.88f;
                case CinematicShot.RearSweep:
                case CinematicShot.NoseSweep:
                case CinematicShot.SideGlide:
                        return 0.80f;
                case CinematicShot.NozzleWideClose:
                case CinematicShot.CockpitFrontQuarter:
                case CinematicShot.CockpitOverShoulder:
                case CinematicShot.WingtipLookBack:
                case CinematicShot.DutchFrontLow:
                case CinematicShot.LowRearCenter:
                        return 0.62f;
                case CinematicShot.LowAltitudeFlyby:
                        return 0.75f;
                default:
                        return 0.72f;
            }
        }
        private static float GetAimSmoothTime(CinematicShot shot)
        {
            switch (shot)
            {
                case CinematicShot.HeadOnPass:
                case CinematicShot.LateralFlyby:
                        return 0.82f;
                case CinematicShot.FormationShot:
                        return 0.72f;
                case CinematicShot.WideAngleHero:
                case CinematicShot.RearUndersideHero:
                case CinematicShot.FovReveal:
                        return 0.62f;
                case CinematicShot.WideScenicTracking:
                        return 0.78f;
                case CinematicShot.DelayedPan:
                        return 1.15f;
                case CinematicShot.DiagonalOrbit:
                case CinematicShot.HighToLowOrbit:
                case CinematicShot.ReverseOrbit:
                case CinematicShot.DutchOrbit:
                        return 0.82f;
                case CinematicShot.EngineShot:
                case CinematicShot.WingShot:
                        return 0.58f;

                case CinematicShot.FullOrbit:
                case CinematicShot.HalfOrbit:
                case CinematicShot.CorkscrewOrbit:
                        return 0.68f;
                case CinematicShot.RearNozzleTelephoto:
                case CinematicShot.QuarterNozzleTelephoto:
                case CinematicShot.SideTelephoto:
                case CinematicShot.HeadOnTelephoto:
                        return 0.62f;
                case CinematicShot.OverheadOrbit:
                case CinematicShot.UnderbellyOrbit:
                case CinematicShot.TeleOrbit:
                        return 0.80f;
                default:
                        return 0.55f;
            }
        }
        private static Vector3 SmoothTrackingPosition(
            CameraTVState state, ShotRuntime runtime, Vector3 targetPosition, Vector3
            desiredWorldPosition)
        {
            Vector3 desiredOffset = desiredWorldPosition - targetPosition;
            float maximumOffset = runtime.ActiveShot == CinematicShot.FormationShot
            ? Mathf.Max(GetTargetSize(state) * 6.0f, 1200f * 1.6f)
            : Mathf.Max(GetTargetSize(state) * 6.0f, 45f);
            // Bad velocity/transform data must never send a camera to an unbounded world point.
            if (!IsFiniteVector(desiredOffset))
            {
                desiredOffset = runtime.HasSmoothedCameraOffset
                ? runtime.SmoothedCameraOffset
                : Vector3.back * Mathf.Min(maximumOffset, 60f);
                runtime.CameraOffsetVelocity = Vector3.zero;
            }
            else
            {
                desiredOffset = Vector3.ClampMagnitude(desiredOffset, maximumOffset);
            }
            if (!runtime.HasSmoothedCameraOffset)
            {
                runtime.SmoothedCameraOffset = desiredOffset;
                runtime.CameraOffsetVelocity = Vector3.zero;
                runtime.HasSmoothedCameraOffset = true;
            }
            runtime.SmoothedCameraOffset = Vector3.SmoothDamp(
                runtime.SmoothedCameraOffset,
                desiredOffset,
                ref runtime.CameraOffsetVelocity,
                GetCameraOffsetSmoothTime(runtime.ActiveShot),
                Mathf.Max(maximumOffset * 4f, 120f),
                Time.unscaledDeltaTime);
            return targetPosition + runtime.SmoothedCameraOffset;

        }
        private static bool IsFiniteVector(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z) &&
                !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);
        }
        private static Vector3 KeepCameraAboveTerrain(Vector3 desiredPosition, Vector3
            targetPosition, float size)
        {
            Vector3 rayOrigin = desiredPosition + Vector3.up * 1200f;
            RaycastHit hit;
            if (Physics.Raycast(rayOrigin, Vector3.down, out hit, 2400f,
                        ~PhysicsLayers.ExclusionZonesMask, QueryTriggerInteraction.Ignore))
            {
                float clearance = Mathf.Max(2.2f, size * 0.13f);
                desiredPosition.y = Mathf.Max(desiredPosition.y, hit.point.y + clearance);
            }
            else
            {
                desiredPosition.y = Mathf.Max(desiredPosition.y, targetPosition.y - size * 0.70f);
            }
            return desiredPosition;
        }
        private static Vector3 GetPairHeading(Rigidbody primary, Rigidbody wingman, Vector3
            fallback)
        {
            Vector3 first = primary != null ? Vector3.ProjectOnPlane(primary.transform.forward,
                Vector3.up) : fallback;
            Vector3 second = wingman != null ?
                Vector3.ProjectOnPlane(wingman.transform.forward, Vector3.up) : fallback;
            Vector3 result = first + second;
            if (result.sqrMagnitude < 0.001f)
                result = fallback;
            return result.normalized;
        }
        private static void UpdateSmoothedHeading(ShotRuntime runtime, Rigidbody
            targetBody)
        {
            Vector3 measuredHeading = Vector3.ProjectOnPlane(targetBody.transform.forward,
                Vector3.up);
            if (measuredHeading.sqrMagnitude < 0.001f)
                measuredHeading = runtime.HasSmoothedHeading
            ? runtime.SmoothedHeading

            : Vector3.ProjectOnPlane(targetBody.linearVelocity, Vector3.up);
            if (measuredHeading.sqrMagnitude < 0.001f)
                measuredHeading = Vector3.forward;
            measuredHeading.Normalize();
            if (!runtime.HasSmoothedHeading)
            {
                runtime.SmoothedHeading = measuredHeading;
                runtime.HasSmoothedHeading = true;
            }
            else
            {
                float blend = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.48f);
                runtime.SmoothedHeading = Vector3.Slerp(runtime.SmoothedHeading,
                    measuredHeading, blend);
                if (runtime.SmoothedHeading.sqrMagnitude < 0.001f)
                    runtime.SmoothedHeading = measuredHeading;
            }
        }
                // Called every LateUpdate. If the game's own camera code touched the FOV after our
        // update, put our value back so a hard cut really is a hard cut on screen.
        internal static void ReassertFov()
        {
            if (Runtimes.Count == 0)
                return;
            foreach (KeyValuePair<CameraTVState, ShotRuntime> pair in Runtimes)
            {
                ShotRuntime runtime = pair.Value;
                if (runtime == null || !runtime.HasActiveShot || !runtime.HasOutputFov ||
                        runtime.LastCamera == null || !IsTrackingShot(runtime.ActiveShot))
                {
                    continue;
                }
                UnityEngine.Camera mainCamera = runtime.LastCamera.mainCamera;
                if (mainCamera == null)
                    continue;
                if (Mathf.Abs(mainCamera.fieldOfView - runtime.OutputFov) <= 0.01f)
                    continue;
                mainCamera.fieldOfView = runtime.OutputFov;
            }
        }

        private static void DisableNativeCameraTransition(CameraTVState state)
        {
            // The native TV-camera timer blends the previous camera pose into a new one.
            // Cinematic shots own their pose and must switch directly at each shot boundary.
            if (state == null || TransitionTimerField == null)
                return;

            try
            {
                TransitionTimerField.SetValue(state, 0f);
            }
            catch
            {
            }
        }

        private static bool IsGameCameraTransitioning(CameraTVState state)
        {
            if (TransitionTimerField == null)
                return false;
            object value = TransitionTimerField.GetValue(state);
            return value is float && (float)value > 0f;
        }
        private static Vector3 GetHorizontalHeading(Vector3 direction, Rigidbody body)
        {
            Vector3 heading = Vector3.ProjectOnPlane(direction, Vector3.up);
            if (heading.sqrMagnitude < 0.001f && body != null)
                heading = Vector3.ProjectOnPlane(body.transform.forward, Vector3.up);

            if (heading.sqrMagnitude < 0.001f)
                heading = Vector3.forward;
            return heading.normalized;
        }
        private static float GetTargetSize(CameraTVState state)
        {
            if (TargetSizeField == null)
                return 20f;
            float value = (float)TargetSizeField.GetValue(state);
            return Mathf.Max(value, 5f);
        }
        private static float SmoothStep(float value)
        {
            float t = Mathf.Clamp01(value);
            return t * t * (3f - 2f * t);
        }
        private static void ResetPanTilt(CameraTVState state)
        {
            if (state == null)
                return;
            if (PanTiltViewField != null)
                PanTiltViewField.SetValue(state, Vector2.zero);
            if (DesiredPanTiltViewField != null)
                DesiredPanTiltViewField.SetValue(state, Vector2.zero);
        }

        private static void ClampNativePanTiltState(CameraTVState state)
        {
            if (state == null)
                return;

            ClampNativePanTiltField(state, PanTiltViewField);
            ClampNativePanTiltField(state, DesiredPanTiltViewField);
        }

        private static void ClampNativePanTiltField(
            CameraTVState state, FieldInfo field)
        {
            if (state == null || field == null)
                return;

            try
            {
                object value = field.GetValue(state);
                if (!(value is Vector2))
                    return;

                Vector2 panTilt = (Vector2)value;
                bool invalid = float.IsNaN(panTilt.x) || float.IsInfinity(panTilt.x) ||
                    float.IsNaN(panTilt.y) || float.IsInfinity(panTilt.y);

                Vector2 clamped = invalid
                    ? Vector2.zero
                    : new Vector2(
                        Mathf.Clamp(panTilt.x, -MaximumManualPanAngle, MaximumManualPanAngle),
                        Mathf.Clamp(panTilt.y, -MaximumManualTiltAngle, MaximumManualTiltAngle));

                if (invalid || (clamped - panTilt).sqrMagnitude > 0.0001f)
                    field.SetValue(state, clamped);
            }
            catch
            {
            }
        }

        private static Vector2 GetManualPanTiltOffset(CameraTVState state)
        {
            if (state == null || PanTiltViewField == null)
                return Vector2.zero;

            try
            {
                object value = PanTiltViewField.GetValue(state);
                if (!(value is Vector2))
                    return Vector2.zero;

                Vector2 panTilt = (Vector2)value;
                if (float.IsNaN(panTilt.x) || float.IsInfinity(panTilt.x) ||
                        float.IsNaN(panTilt.y) || float.IsInfinity(panTilt.y))
                    return Vector2.zero;

                // panTiltView is the game's smoothed angle pair (degrees): X = pan,
                // Y = tilt. Restrict it to a modest range so manual input only nudges
                // the framing and cannot swing the camera away from the aircraft.
                return new Vector2(
                    Mathf.Clamp(panTilt.x, -MaximumManualPanAngle, MaximumManualPanAngle),
                    Mathf.Clamp(panTilt.y, -MaximumManualTiltAngle, MaximumManualTiltAngle));
            }
            catch
            {
                return Vector2.zero;
            }
        }

        private static void SetCameraPivotPosition(CameraStateManager camera, Vector3
            position)
        {
            GlobalPosition globalPosition = position.ToGlobalPosition();
            globalPosition.y = Mathf.Max(globalPosition.y, MinimumCameraHeight);
            camera.cameraPivot.localPosition = globalPosition.AsVector3();
        }
    }
    // BepInEx ConfigurationManager discovers this type by name and field names.
    // Keeping the attributes in this plugin avoids a hard dependency on ConfigurationManager.dll.
    internal sealed class ConfigurationManagerAttributes
    {
        public Action<ConfigEntryBase> CustomDrawer;
        public bool? HideSettingName;
        public bool? HideDefaultButton;
        public bool? Browsable;
        public int? Order;
    }
    [HarmonyPatch(typeof(CameraTVState), "EnterState")]
    internal static class CameraTVStateEnterPatch
    {
        private static void Prefix(CameraTVState __instance)
        {
            ShotDirector.Begin(__instance);
        }
    }
    [HarmonyPatch(typeof(CameraTVState), "LeaveState")]
    internal static class CameraTVStateLeavePatch
    {
        private static void Prefix(CameraTVState __instance)
        {
            ShotDirector.PrepareForExit(__instance);
        }

        private static void Postfix(CameraTVState __instance)
        {
            ShotDirector.End(__instance);
        }
    }

    // Keyboard path: CameraStateManager.LateUpdate calls currentState.ChangeState()
    // when the user releases the Switch View binding.
    [HarmonyPatch(typeof(CameraTVState), "ChangeState")]
    internal static class CameraTVStateManualSwitchPatch
    {
        private static void Prefix(CameraStateManager cam, out CameraStateManager __state)
        {
            __state = cam;
            ShotDirector.BeginManualCameraSwitch(__state);
        }

        private static void Postfix(CameraStateManager __state)
        {
            ShotDirector.EndManualCameraSwitch(__state);
        }
    }

    // Menu path: these six button handlers call CameraStateManager.SwitchState() directly.
    [HarmonyPatch]
    internal static class CameraControlUIManualSwitchPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamFree");
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamCockpit");
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamOrbit");
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamChase");
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamControlled");
            yield return AccessTools.Method(typeof(CameraControlUI), "SetCamFlyby");
        }

        private static void Prefix(out CameraStateManager __state)
        {
            __state = CameraControlUI.cam;
            ShotDirector.BeginManualCameraSwitch(__state);
        }

        private static void Postfix(CameraStateManager __state)
        {
            ShotDirector.EndManualCameraSwitch(__state);
        }
    }

    [HarmonyPatch(typeof(CameraTVState), "GetTVCamPoint")]
    internal static class CameraTVStateGetPointPatch
    {
        private static bool Prefix(CameraTVState __instance, Vector3 targetPos, Vector3
            targetVel)
        {
            return ShotDirector.ChooseAndPlaceShot(__instance, targetPos, targetVel);
        }
    }
    [HarmonyPatch(typeof(CameraTVState), "UpdateState")]
    internal static class CameraTVStateUpdatePatch
    {
        private static void Prefix(CameraTVState __instance, CameraStateManager cam)
        {
            ShotDirector.BeforeUpdate(__instance, cam);
        }
        private static void Postfix(CameraTVState __instance, CameraStateManager cam)
        {
            ShotDirector.AfterUpdate(__instance, cam);
        }
    }
}
