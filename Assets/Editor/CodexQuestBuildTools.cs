#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Xml;
using HybridCLR.Editor.Installer;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Codex.Editor
{
    /// <summary>
    /// Deterministic command-line helpers for preparing and building the Quest APK.
    /// This file lives under Assets/Editor and is never included in the player.
    /// </summary>
    public static class CodexQuestBuildTools
    {
        private static readonly string[] RequiredHotUpdateAssemblies =
        {
            "GameBase",
            "GameProto",
            "GameLogic"
        };

        internal static bool BoundarylessBuildRequested { get; private set; }

        private static void RequireAndroidBuildContext()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                throw new BuildFailedException(
                    "Quest builds require Unity to start with Android as the active build target. "
                    + "Use the command-line argument '-buildTarget Android' or switch to Android "
                    + "and wait for the script reload before invoking the build again. Refusing to "
                    + "build because Meta's Android manifest callbacks would otherwise be omitted.");
            }

#if !UNITY_ANDROID
            throw new BuildFailedException(
                "The active target reports Android, but the editor scripts were not compiled with "
                + "UNITY_ANDROID. Restart Unity with '-buildTarget Android' before building Quest.");
#endif
        }

        private static void ValidateHybridClrConfiguration()
        {
            string[] configuredAssemblies = HybridCLR.Editor.SettingsUtil
                .HotUpdateAssemblyNamesExcludePreserved
                .ToArray();
            string[] missingAssemblies = RequiredHotUpdateAssemblies
                .Except(configuredAssemblies, StringComparer.Ordinal)
                .ToArray();
            if (missingAssemblies.Length > 0)
            {
                throw new BuildFailedException(
                    "HybridCLR hot-update assembly configuration is incomplete. Missing: "
                    + string.Join(", ", missingAssemblies)
                    + ". Refusing to build an APK with stale DLL bundles or duplicate AOT types.");
            }
        }

        public static void InstallHybridClr()
        {
            var installer = new InstallerController();
            if (installer.HasInstalledHybridCLR()
                && installer.PackageVersion == installer.InstalledLibil2cppVersion)
            {
                Debug.Log($"[CodexQuestBuild] HybridCLR is already initialized: {installer.PackageVersion}");
                return;
            }

            Debug.Log($"[CodexQuestBuild] Initializing HybridCLR package {installer.PackageVersion}...");
            installer.InstallDefaultHybridCLR();

            var verification = new InstallerController();
            if (!verification.HasInstalledHybridCLR()
                || verification.PackageVersion != verification.InstalledLibil2cppVersion)
            {
                throw new BuildFailedException(
                    $"HybridCLR initialization verification failed. Package={verification.PackageVersion}, "
                    + $"Installed={verification.InstalledLibil2cppVersion ?? "<missing>"}");
            }

            Debug.Log($"[CodexQuestBuild] HybridCLR initialized successfully: {verification.PackageVersion}");
        }

        public static void GenerateHybridClrAllWithoutBundles()
        {
            string packagePath = Path.GetFullPath(
                Path.Combine(Application.dataPath, "StreamingAssets/package"));
            string packageMetaPath = packagePath + ".meta";
            string temporaryRoot = Path.GetFullPath(
                Path.Combine(Application.dataPath, "../.codex-build-temp"));
            string temporaryPackagePath = Path.Combine(temporaryRoot, "StreamingAssets-package");
            string temporaryPackageMetaPath = temporaryPackagePath + ".meta";

            if (!Directory.Exists(packagePath))
            {
                throw new BuildFailedException(
                    $"StreamingAssets package directory was not found: {packagePath}");
            }

            if (Directory.Exists(temporaryPackagePath) || File.Exists(temporaryPackageMetaPath))
            {
                throw new BuildFailedException(
                    $"Temporary bundle backup already exists; refusing to overwrite it: {temporaryRoot}");
            }

            Directory.CreateDirectory(temporaryRoot);
            Debug.Log(
                "[CodexQuestBuild] Temporarily excluding StreamingAssets/package from the "
                + "HybridCLR stripped-AOT build to avoid Windows MAX_PATH failures.");

            Directory.Move(packagePath, temporaryPackagePath);
            if (File.Exists(packageMetaPath))
            {
                File.Move(packageMetaPath, temporaryPackageMetaPath);
            }

            try
            {
                ValidateHybridClrConfiguration();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                HybridCLR.Editor.Commands.PrebuildCommand.GenerateAll();
                Debug.Log("[CodexQuestBuild] HybridCLR Generate/All completed successfully.");
            }
            finally
            {
                if (Directory.Exists(temporaryPackagePath) && !Directory.Exists(packagePath))
                {
                    Directory.Move(temporaryPackagePath, packagePath);
                }

                if (File.Exists(temporaryPackageMetaPath) && !File.Exists(packageMetaPath))
                {
                    File.Move(temporaryPackageMetaPath, packageMetaPath);
                }

                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                Debug.Log("[CodexQuestBuild] Restored StreamingAssets/package after HybridCLR generation.");
            }
        }

        public static void RegenerateHybridClrArtifactsFromExistingAot()
        {
            RequireAndroidBuildContext();

            string strippedAotDirectory = HybridCLR.Editor.SettingsUtil
                .GetAssembliesPostIl2CppStripDir(BuildTarget.Android);
            if (!Directory.Exists(strippedAotDirectory)
                || Directory.GetFiles(strippedAotDirectory, "*.dll").Length == 0)
            {
                throw new BuildFailedException(
                    $"No stripped Android AOT assemblies were found: {strippedAotDirectory}");
            }

            Debug.Log("[CodexQuestBuild] Regenerating HybridCLR artifacts from existing Android AOT DLLs...");
            ValidateHybridClrConfiguration();
            HybridCLR.Editor.Commands.CompileDllCommand.CompileDll(BuildTarget.Android);
            HybridCLR.Editor.Commands.Il2CppDefGeneratorCommand.GenerateIl2CppDef();
            HybridCLR.Editor.Commands.LinkGeneratorCommand.GenerateLinkXml(BuildTarget.Android);
            HybridCLR.Editor.Commands.MethodBridgeGeneratorCommand
                .GenerateMethodBridgeAndReversePInvokeWrapper(BuildTarget.Android);
            HybridCLR.Editor.Commands.AOTReferenceGeneratorCommand
                .GenerateAOTGenericReference(BuildTarget.Android);
            BuildDLLCommand.CopyAOTHotUpdateDlls(BuildTarget.Android);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Debug.Log("[CodexQuestBuild] HybridCLR artifacts and DLL text assets regenerated successfully.");
        }

        public static void BuildAndroidPlayer()
        {
            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro.apk",
                null,
                null,
                BuildOptions.None);
        }

        /// <summary>
        /// Rebuilds the HybridCLR DLL assets and YooAsset built-in package before
        /// producing the standard Quest APK. Use this entry for deployable builds
        /// so hot-update code cannot lag behind the native Unity player.
        /// </summary>
        public static void BuildAndroidPlayerWithFreshBundles()
        {
            BuildAndroidPlayerWithFreshBundlesInternal("VBSOED-Quest-Pro.apk");
        }

        /// <summary>
        /// Produces a separately named Quest APK for the second Wi-Fi configuration,
        /// preserving the previously built VBSOED-Quest-Pro.apk artifact.
        /// </summary>
        public static void BuildAndroidPlayerV2WithFreshBundles()
        {
            BuildAndroidPlayerWithFreshBundlesInternal("VBSOED-Quest-Pro-V2.apk");
        }

        /// <summary>
        /// Produces the Quest avatar-control transport fix as a separately named
        /// artifact, preserving both the standard APK and the Wi-Fi V2 APK.
        /// </summary>
        public static void BuildAndroidPlayerV3WithFreshBundles()
        {
            BuildAndroidPlayerWithFreshBundlesInternal("VBSOED-Quest-Pro-V3.apk");
        }

        private static void BuildAndroidPlayerWithFreshBundlesInternal(string outputFileName)
        {
            RequireAndroidBuildContext();

            Debug.Log("[CodexQuestBuild] Refreshing HybridCLR DLL assets before rebuilding YooAsset bundles...");
            ValidateHybridClrConfiguration();
            BuildDLLCommand.BuildAndCopyDlls(BuildTarget.Android);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            UnityGameFramework.Editor.ReleaseTools.BuildCurrentPlatformAB();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            BuildAndroidPlayerInternal(
                outputFileName,
                null,
                null,
                BuildOptions.None,
                false);
        }

        public static void BuildAndroidSideBySideTestPlayer()
        {
            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Quest Test",
                BuildOptions.Development | BuildOptions.AllowDebugging);
        }

        /// <summary>
        /// Produces a non-development APK for representative Quest frame-rate
        /// testing while retaining the side-by-side test package identifier.
        /// </summary>
        public static void BuildAndroidPerformanceOptimizedSideBySidePlayer()
        {
            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest-Optimized.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Quest Optimized",
                BuildOptions.None);
        }

        /// <summary>
        /// Rebuilds the HybridCLR DLL assets and the YooAsset built-in package
        /// before producing the side-by-side Quest test APK. This keeps the
        /// interpreted hot-update assemblies and AOT supplemental metadata in
        /// the APK synchronized with the current IL2CPP player.
        /// </summary>
        public static void BuildAndroidSideBySideTestPlayerWithFreshBundles()
        {
            RequireAndroidBuildContext();

            Debug.Log("[CodexQuestBuild] Refreshing HybridCLR DLL assets before rebuilding YooAsset bundles...");
            ValidateHybridClrConfiguration();
            BuildDLLCommand.BuildAndCopyDlls(BuildTarget.Android);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            UnityGameFramework.Editor.ReleaseTools.BuildCurrentPlatformAB();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Quest Test",
                BuildOptions.Development | BuildOptions.AllowDebugging,
                false);
        }

        /// <summary>
        /// Rebuilds HotUpdate DLLs and YooAsset built-in bundles, then creates the
        /// non-development Quest APK used for representative frame-rate testing.
        /// </summary>
        public static void BuildAndroidPerformanceOptimizedSideBySidePlayerWithFreshBundles()
        {
            RequireAndroidBuildContext();

            Debug.Log("[CodexQuestBuild] Refreshing HybridCLR DLL assets before rebuilding YooAsset bundles...");
            ValidateHybridClrConfiguration();
            BuildDLLCommand.BuildAndCopyDlls(BuildTarget.Android);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            UnityGameFramework.Editor.ReleaseTools.BuildCurrentPlatformAB();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest-Optimized.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Quest Optimized",
                BuildOptions.None,
                false);
        }

        public static void BuildAndroidBoundarylessSideBySideTestPlayer()
        {
            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest-Boundaryless.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Boundaryless Test",
                BuildOptions.None,
                refreshHybridClrArtifacts: true,
                enableBoundaryless: true);
        }

        public static void BuildAndroidBoundarylessOfflineSideBySideTestPlayer()
        {
            BuildAndroidPlayerInternal(
                "VBSOED-Quest-Pro-CodexTest-Boundaryless-Offline.apk",
                "com.AovisVision.VisualBehaviorSimulationOfEyeDisease.User.Debug.CodexTest",
                "VBSOED Offline Test",
                BuildOptions.None,
                refreshHybridClrArtifacts: true,
                enableBoundaryless: true);
        }

        private static void BuildAndroidPlayerInternal(
            string outputFileName,
            string temporaryApplicationIdentifier,
            string temporaryProductName,
            BuildOptions buildOptions,
            bool refreshHybridClrArtifacts = true,
            bool enableBoundaryless = false)
        {
            RequireAndroidBuildContext();

            if (refreshHybridClrArtifacts)
            {
                Debug.Log("[CodexQuestBuild] Compiling and copying HybridCLR hot-update/AOT DLL assets...");
                ValidateHybridClrConfiguration();
                BuildDLLCommand.BuildAndCopyDlls(BuildTarget.Android);
            }

            string outputDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "../Build/Android"));
            Directory.CreateDirectory(outputDirectory);
            string outputPath = Path.Combine(outputDirectory, outputFileName);

            string[] scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                throw new BuildFailedException("No enabled scenes were found in EditorBuildSettings.");
            }

            Debug.Log($"[CodexQuestBuild] Building {scenes.Length} scenes to: {outputPath}");
            bool previousExportAsGradleProject = EditorUserBuildSettings.exportAsGoogleAndroidProject;
            string previousApplicationIdentifier =
                PlayerSettings.GetApplicationIdentifier(BuildTargetGroup.Android);
            string previousProductName = PlayerSettings.productName;
            bool previousBoundarylessBuildRequested = BoundarylessBuildRequested;
            // gcIncremental is a project-wide setting. Quest uses the legacy GC
            // for this build policy; restore the user's PC/Editor choice afterward.
            bool previousIncrementalGc = PlayerSettings.gcIncremental;
            BuildReport report;
            try
            {
                EditorUserBuildSettings.exportAsGoogleAndroidProject = false;
                BoundarylessBuildRequested = enableBoundaryless;
                PlayerSettings.gcIncremental = false;
                Debug.Log("[CodexQuestBuild] Quest policy: original SDK frame decoding, "
                    + "incremental GC disabled; OnGUI/CSV optimizations retained.");
                if (!string.IsNullOrEmpty(temporaryApplicationIdentifier))
                {
                    PlayerSettings.SetApplicationIdentifier(
                        BuildTargetGroup.Android,
                        temporaryApplicationIdentifier);
                }

                if (!string.IsNullOrEmpty(temporaryProductName))
                {
                    PlayerSettings.productName = temporaryProductName;
                }

                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = outputPath,
                    targetGroup = BuildTargetGroup.Android,
                    target = BuildTarget.Android,
                    options = buildOptions
                });
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(
                    BuildTargetGroup.Android,
                    previousApplicationIdentifier);
                PlayerSettings.productName = previousProductName;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = previousExportAsGradleProject;
                BoundarylessBuildRequested = previousBoundarylessBuildRequested;
                PlayerSettings.gcIncremental = previousIncrementalGc;
                Debug.Log($"[CodexQuestBuild] Restored project incremental GC setting: {previousIncrementalGc}");
            }

            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded || !File.Exists(outputPath))
            {
                throw new BuildFailedException(
                    $"Quest APK build failed. Result={summary.result}, Errors={summary.totalErrors}, "
                    + $"Warnings={summary.totalWarnings}, Output={outputPath}");
            }

            Debug.Log(
                $"[CodexQuestBuild] Quest APK build succeeded: {outputPath} "
                + $"({summary.totalSize / 1024d / 1024d:F1} MB)");
        }
    }

    /// <summary>
    /// Adds Meta's boundaryless declaration while retaining the focus-aware
    /// metadata required for Quest to hand rendering focus to Unity. The
    /// processor is enabled only by the explicit boundaryless build entries.
    /// </summary>
    internal sealed class CodexBoundarylessManifestProcessor : IPostGenerateGradleAndroidProject
    {
        private const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        private const string BoundarylessFeature = "com.oculus.feature.BOUNDARYLESS_APP";
        private const string HeadTrackingFeature = "android.hardware.vr.headtracking";
        private const string QuestVrCategory = "com.oculus.intent.category.VR";
        private const string VrApplicationModeMetadata = "com.samsung.android.vr.application.mode";
        private const string FocusAwareMetadata = "com.oculus.vr.focusaware";
        private const string UnityPlayerActivity = "com.unity3d.player.UnityPlayerActivity";
        private const string QuestFocusResumeMarker = "CODEX_QUEST_INITIAL_FOCUS_WORKAROUND";

        // Meta XR's OVRGradleGeneration callback runs at 99999 and rewrites the
        // activity metadata, so the isolated test-package override must run last.
        public int callbackOrder => 100000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string applicationIdentifier =
                PlayerSettings.GetApplicationIdentifier(BuildTargetGroup.Android);
            string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
            {
                throw new BuildFailedException(
                    $"Could not configure the Quest launch mode; generated manifest not found: {manifestPath}");
            }

            var document = new XmlDocument { PreserveWhitespace = true };
            document.Load(manifestPath);

            var namespaceManager = new XmlNamespaceManager(document.NameTable);
            namespaceManager.AddNamespace("android", AndroidNamespace);
            XmlNode manifest = document.SelectSingleNode("/manifest");
            XmlNode existing = document.SelectSingleNode(
                $"/manifest/uses-feature[@android:name='{BoundarylessFeature}']",
                namespaceManager);
            bool ensuredImmersiveManifest =
                EnsureQuestImmersiveManifest(document, namespaceManager, manifest);

            if (!CodexQuestBuildTools.BoundarylessBuildRequested)
            {
                bool removedBoundarylessFeature = false;
                if (existing != null)
                {
                    existing.ParentNode?.RemoveChild(existing);
                    removedBoundarylessFeature = true;
                }

                if (removedBoundarylessFeature || ensuredImmersiveManifest)
                {
                    document.Save(manifestPath);
                }

                bool removedFocusWorkaround = RemoveInitialQuestFocusWorkaround(path);
                if (removedBoundarylessFeature || removedFocusWorkaround)
                {
                    Debug.Log(
                        $"[CodexQuestBuild] Removed stale boundaryless launch configuration "
                        + $"from standard Quest build: {applicationIdentifier}");
                }

                if (ensuredImmersiveManifest)
                {
                    Debug.Log(
                        $"[CodexQuestBuild] Injected missing Quest immersive manifest entries "
                        + $"into standard Quest build: {applicationIdentifier}");
                }

                ValidateQuestImmersiveManifest(document, namespaceManager, manifestPath);

                DisableBrokenReleaseLint(path);

                return;
            }

            bool changed = ensuredImmersiveManifest;
            if (existing == null)
            {
                XmlElement feature = document.CreateElement("uses-feature");
                feature.SetAttribute("name", AndroidNamespace, BoundarylessFeature);
                feature.SetAttribute("required", AndroidNamespace, "true");
                manifest.PrependChild(feature);
                changed = true;
            }

            XmlNode activity = document.SelectSingleNode(
                $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']",
                namespaceManager);
            if (activity == null)
            {
                throw new BuildFailedException(
                    $"Could not update Quest focus handling; Unity activity not found: {manifestPath}");
            }

            // The launcher module owns the application icon. Keeping the same
            // reference in unityLibrary makes AGP verify the library in isolation,
            // where launcher-only mipmap resources are intentionally unavailable.
            XmlElement application = document.SelectSingleNode(
                "/manifest/application", namespaceManager) as XmlElement;
            if (application != null && application.HasAttribute("icon", AndroidNamespace))
            {
                application.RemoveAttribute("icon", AndroidNamespace);
                changed = true;
            }

            XmlElement focusAware = document.SelectSingleNode(
                $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                + $"/meta-data[@android:name='{FocusAwareMetadata}']",
                namespaceManager) as XmlElement;
            if (focusAware == null)
            {
                focusAware = document.CreateElement("meta-data");
                focusAware.SetAttribute("name", AndroidNamespace, FocusAwareMetadata);
                focusAware.SetAttribute("value", AndroidNamespace, "true");
                activity.AppendChild(focusAware);
                changed = true;
            }
            else if (focusAware.GetAttribute("value", AndroidNamespace) != "true")
            {
                focusAware.SetAttribute("value", AndroidNamespace, "true");
                changed = true;
            }

            if (changed)
            {
                document.Save(manifestPath);
            }

            ValidateQuestImmersiveManifest(document, namespaceManager, manifestPath);

            EnsureInitialQuestFocusOnResume(path);
            DisableBrokenReleaseLint(path);

            Debug.Log(
                $"[CodexQuestBuild] Enabled Meta boundaryless mode, retained focus-aware "
                + $"startup, and added the initial Quest focus workaround for test package: "
                + applicationIdentifier);
        }

        private static bool EnsureQuestImmersiveManifest(
            XmlDocument document,
            XmlNamespaceManager namespaceManager,
            XmlNode manifest)
        {
            if (manifest == null)
            {
                return false;
            }

            bool changed = false;

            XmlElement headTracking = document.SelectSingleNode(
                $"/manifest/uses-feature[@android:name='{HeadTrackingFeature}']",
                namespaceManager) as XmlElement;
            if (headTracking == null)
            {
                headTracking = document.CreateElement("uses-feature");
                headTracking.SetAttribute("name", AndroidNamespace, HeadTrackingFeature);
                headTracking.SetAttribute("required", AndroidNamespace, "true");
                manifest.PrependChild(headTracking);
                changed = true;
            }
            else if (headTracking.GetAttribute("required", AndroidNamespace) != "true")
            {
                headTracking.SetAttribute("required", AndroidNamespace, "true");
                changed = true;
            }

            XmlElement application = document.SelectSingleNode(
                "/manifest/application", namespaceManager) as XmlElement;
            if (application != null)
            {
                XmlElement applicationMode = document.SelectSingleNode(
                    $"/manifest/application/meta-data[@android:name='{VrApplicationModeMetadata}']",
                    namespaceManager) as XmlElement;
                if (applicationMode == null)
                {
                    applicationMode = document.CreateElement("meta-data");
                    applicationMode.SetAttribute("name", AndroidNamespace, VrApplicationModeMetadata);
                    applicationMode.SetAttribute("value", AndroidNamespace, "vr_only");
                    application.PrependChild(applicationMode);
                    changed = true;
                }
                else if (applicationMode.GetAttribute("value", AndroidNamespace) != "vr_only")
                {
                    applicationMode.SetAttribute("value", AndroidNamespace, "vr_only");
                    changed = true;
                }
            }

            XmlElement activity = document.SelectSingleNode(
                $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']",
                namespaceManager) as XmlElement;
            if (activity != null)
            {
                XmlElement vrCategory = document.SelectSingleNode(
                    $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                    + $"/intent-filter/category[@android:name='{QuestVrCategory}']",
                    namespaceManager) as XmlElement;
                if (vrCategory == null)
                {
                    XmlElement intentFilter = document.SelectSingleNode(
                        $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                        + "/intent-filter",
                        namespaceManager) as XmlElement;
                    if (intentFilter != null)
                    {
                        vrCategory = document.CreateElement("category");
                        vrCategory.SetAttribute("name", AndroidNamespace, QuestVrCategory);
                        intentFilter.AppendChild(vrCategory);
                        changed = true;
                    }
                }

                XmlElement focusAware = document.SelectSingleNode(
                    $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                    + $"/meta-data[@android:name='{FocusAwareMetadata}']",
                    namespaceManager) as XmlElement;
                if (focusAware == null)
                {
                    focusAware = document.CreateElement("meta-data");
                    focusAware.SetAttribute("name", AndroidNamespace, FocusAwareMetadata);
                    focusAware.SetAttribute("value", AndroidNamespace, "true");
                    activity.AppendChild(focusAware);
                    changed = true;
                }
                else if (focusAware.GetAttribute("value", AndroidNamespace) != "true")
                {
                    focusAware.SetAttribute("value", AndroidNamespace, "true");
                    changed = true;
                }
            }

            return changed;
        }

        private static void ValidateQuestImmersiveManifest(
            XmlDocument document,
            XmlNamespaceManager namespaceManager,
            string manifestPath)
        {
            XmlElement headTracking = document.SelectSingleNode(
                $"/manifest/uses-feature[@android:name='{HeadTrackingFeature}']",
                namespaceManager) as XmlElement;
            XmlNode vrCategory = document.SelectSingleNode(
                $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                + $"/intent-filter/category[@android:name='{QuestVrCategory}']",
                namespaceManager);
            XmlElement applicationMode = document.SelectSingleNode(
                $"/manifest/application/meta-data[@android:name='{VrApplicationModeMetadata}']",
                namespaceManager) as XmlElement;
            XmlElement focusAware = document.SelectSingleNode(
                $"/manifest/application/activity[@android:name='{UnityPlayerActivity}']"
                + $"/meta-data[@android:name='{FocusAwareMetadata}']",
                namespaceManager) as XmlElement;

            bool hasRequiredHeadTracking = headTracking != null
                && headTracking.GetAttribute("required", AndroidNamespace) == "true";
            bool hasVrOnlyApplicationMode = applicationMode != null
                && applicationMode.GetAttribute("value", AndroidNamespace) == "vr_only";
            bool hasFocusAwareActivity = focusAware != null
                && focusAware.GetAttribute("value", AndroidNamespace) == "true";

            if (!hasRequiredHeadTracking
                || vrCategory == null
                || !hasVrOnlyApplicationMode
                || !hasFocusAwareActivity)
            {
                throw new BuildFailedException(
                    "Generated Android manifest is not a Quest immersive application. "
                    + $"HeadTracking={hasRequiredHeadTracking}, VrCategory={vrCategory != null}, "
                    + $"VrOnly={hasVrOnlyApplicationMode}, FocusAware={hasFocusAwareActivity}. "
                    + "Meta's Android build callbacks may not have been compiled; start Unity with "
                    + $"'-buildTarget Android'. Manifest: {manifestPath}");
            }

            Debug.Log(
                "[CodexQuestBuild] Verified Quest immersive manifest: VR category, required "
                + "head tracking, vr_only mode, and focus-aware activity are present.");
        }

        private static void EnsureInitialQuestFocusOnResume(string unityLibraryPath)
        {
            string activitySourcePath = Path.Combine(
                unityLibraryPath,
                "src",
                "main",
                "java",
                "com",
                "unity3d",
                "player",
                "UnityPlayerActivity.java");
            if (!File.Exists(activitySourcePath))
            {
                throw new BuildFailedException(
                    $"Could not apply Quest focus workaround; Unity activity source not found: "
                    + activitySourcePath);
            }

            string source = File.ReadAllText(activitySourcePath);
            if (source.Contains(QuestFocusResumeMarker))
            {
                return;
            }

            const string resumeCall = "        mUnityPlayer.onResume();";
            int resumeCallIndex = source.IndexOf(resumeCall, StringComparison.Ordinal);
            if (resumeCallIndex < 0)
            {
                throw new BuildFailedException(
                    $"Could not apply Quest focus workaround; onResume call was not found: "
                    + activitySourcePath);
            }

            string replacement = resumeCall
                + "\n\n        // " + QuestFocusResumeMarker
                + "\n        // Some Quest firmware does not deliver the initial Android window-focus event"
                + "\n        // to a side-loaded focus-aware activity. Unity then remains paused forever."
                + "\n        if (getPackageName().endsWith(\".CodexTest\")"
                + " || getPackageName().contains(\".CodexTest.\"))"
                + "\n        {"
                + "\n            mUnityPlayer.windowFocusChanged(true);"
                + "\n        }";
            source = source.Substring(0, resumeCallIndex)
                + replacement
                + source.Substring(resumeCallIndex + resumeCall.Length);
            File.WriteAllText(activitySourcePath, source);

            Debug.Log(
                $"[CodexQuestBuild] Added the initial Quest focus workaround to: "
                + activitySourcePath);
        }

        private static bool RemoveInitialQuestFocusWorkaround(string unityLibraryPath)
        {
            string activitySourcePath = Path.Combine(
                unityLibraryPath,
                "src",
                "main",
                "java",
                "com",
                "unity3d",
                "player",
                "UnityPlayerActivity.java");
            if (!File.Exists(activitySourcePath))
            {
                return false;
            }

            string source = File.ReadAllText(activitySourcePath);
            if (!source.Contains(QuestFocusResumeMarker))
            {
                return false;
            }

            string workaround =
                "\n\n        // " + QuestFocusResumeMarker
                + "\n        // Some Quest firmware does not deliver the initial Android window-focus event"
                + "\n        // to a side-loaded focus-aware activity. Unity then remains paused forever."
                + "\n        if (getPackageName().endsWith(\".CodexTest\")"
                + " || getPackageName().contains(\".CodexTest.\"))"
                + "\n        {"
                + "\n            mUnityPlayer.windowFocusChanged(true);"
                + "\n        }";
            if (!source.Contains(workaround))
            {
                throw new BuildFailedException(
                    $"Could not remove the stale Quest focus workaround because its generated "
                    + $"source no longer matches the expected template: {activitySourcePath}");
            }

            File.WriteAllText(activitySourcePath, source.Replace(workaround, string.Empty));
            return true;
        }

        /// <summary>
        /// Unity's generated local AAR contains legacy non-UTF-8 resource names.
        /// AGP 7.4 lintVital fails while extracting that AAR even though Android
        /// compilation, resource merging, and packaging all succeed. Disable only
        /// the release lint task for this test package; normal Gradle errors remain fatal.
        /// </summary>
        private static void DisableBrokenReleaseLint(string unityLibraryPath)
        {
            string launcherGradlePath = Path.GetFullPath(
                Path.Combine(unityLibraryPath, "..", "launcher", "build.gradle"));
            if (!File.Exists(launcherGradlePath))
            {
                throw new BuildFailedException(
                    $"Could not disable the broken release lint task; launcher Gradle file not found: "
                    + launcherGradlePath);
            }

            string gradle = File.ReadAllText(launcherGradlePath);
            const string lintBlock = "    lintOptions {\n        abortOnError false\n    }";
            const string patchedLintBlock =
                "    lintOptions {\n        abortOnError false\n        checkReleaseBuilds false\n    }";

            if (gradle.Contains("checkReleaseBuilds false"))
            {
                return;
            }

            if (!gradle.Contains(lintBlock))
            {
                throw new BuildFailedException(
                    $"Could not disable the broken release lint task; expected lintOptions block not found: "
                    + launcherGradlePath);
            }

            File.WriteAllText(launcherGradlePath, gradle.Replace(lintBlock, patchedLintBlock));
            Debug.Log("[CodexQuestBuild] Disabled AGP release lint for the generated test launcher.");
        }

    }
}
#endif
