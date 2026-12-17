// Command line build script for Unity 2017.4 to 2022 (projects without Build Profiles).
// Builds the scenes ticked in File > Build Settings for one target and exits with
// code 0 on success or 1 on failure, so Jenkins can tell whether the build worked.
//
// Written in C# 4 (no string interpolation or ?.) so it compiles on Unity 2017.x
// with the legacy .NET 3.5 scripting runtime.
//
// CLI usage example:
//   Unity -batchmode -quit -projectPath . -buildTarget Linux64 -buildType Release
//         -executeMethod CommandLineBuild.Build -logFile build.log
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
#if UNITY_2018_1_OR_NEWER
using UnityEditor.Build.Reporting;
#endif

public static class CommandLineBuild
{
  /// <summary>
  /// Builds the enabled scenes for -buildTarget (Linux64, Win64, WebGL, Android or WindowsStoreApps) into Builds/{target}/{buildType}/.
  /// Optional arguments: -buildType Release|Development, -devBuild, -outputPath path.
  /// </summary>
  public static void Build()
  {
    try
    {
      Environment.ExitCode = BuildInternal() ? 0 : 1;
    }
    catch (Exception e)
    {
      Debug.LogError("[CLI Build] FAILED with exception: " + e);
      Environment.ExitCode = 1;
    }
    EditorApplication.Exit(Environment.ExitCode);
  }

  private static bool BuildInternal()
  {
    string targetName = GetCommandLineArgument("-buildTarget");
    if (string.IsNullOrEmpty(targetName))
    {
      Debug.LogError("[CLI Build] Error: '-buildTarget' argument is missing (use Linux64, Win64, WebGL, Android or WindowsStoreApps).");
      return false;
    }

    BuildTarget target;
    BuildTargetGroup group;
    if (!TryGetTarget(targetName, out target, out group))
    {
      Debug.LogError("[CLI Build] Error: unsupported -buildTarget '" + targetName + "' (use Linux64, Win64, WebGL, Android or WindowsStoreApps).");
      return false;
    }

    bool development = HasCommandLineFlag("-devBuild");
    string buildType = GetCommandLineArgument("-buildType");
    if (string.IsNullOrEmpty(buildType))
    {
      buildType = development ? "Development" : "Release";
    }
    else if (buildType.Equals("Development", StringComparison.OrdinalIgnoreCase))
    {
      development = true;
    }

    // 1. Scenes: every scene ticked in File > Build Settings
    List<string> scenes = new List<string>();
    foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
    {
      if (scene.enabled && !string.IsNullOrEmpty(scene.path))
      {
        scenes.Add(scene.path);
      }
    }
    if (scenes.Count == 0)
    {
      Debug.LogError("[CLI Build] Error: no scenes are enabled in File > Build Settings. Add your scenes there and commit ProjectSettings/EditorBuildSettings.asset.");
      return false;
    }
    Debug.Log("[CLI Build] Scenes: " + string.Join(", ", scenes.ToArray()));

    // 2. Switch platform (normally already done by Unity's own -buildTarget argument)
    if (EditorUserBuildSettings.activeBuildTarget != target)
    {
      Debug.Log("[CLI Build] Switching active build target to " + target + ".");
      if (!EditorUserBuildSettings.SwitchActiveBuildTarget(group, target))
      {
        Debug.LogError("[CLI Build] Error: could not switch to " + target + ". Is the platform module installed for this Unity version?");
        return false;
      }
    }

    // 3. Output path: Builds/{target}/{buildType}/
    string outputPath = GetCommandLineArgument("-outputPath");
    if (string.IsNullOrEmpty(outputPath))
    {
      string baseDir = Path.Combine(Path.Combine("Builds", targetName), buildType);
      outputPath = GetDefaultBinaryPath(baseDir, target, Application.productName);
    }
    string directory = (target == BuildTarget.WebGL || target == BuildTarget.WSAPlayer) ? outputPath : Path.GetDirectoryName(outputPath);
    if (!string.IsNullOrEmpty(directory))
    {
      // Start from an empty folder, so an old player can't be mistaken for this build's output
      if (Directory.Exists(directory))
      {
        Directory.Delete(directory, true);
      }
      Directory.CreateDirectory(directory);
    }
    Debug.Log("[CLI Build] Target: " + target + ", type: " + buildType + ", output path: '" + outputPath + "'");

    BuildPlayerOptions options = new BuildPlayerOptions();
    options.scenes = scenes.ToArray();
    options.target = target;
    options.locationPathName = outputPath;
    options.options = BuildOptions.None;
    if (development)
    {
      Debug.Log("[CLI Build] Enabling Development Build flag.");
      options.options |= BuildOptions.Development;
    }
#if UNITY_2018_1_OR_NEWER
    options.targetGroup = group;
#endif

    // 4. Platform settings the agent has to provide
    ConfigurePlatform(target);

    // 5. Use Mono where IL2CPP cannot build on this machine, then put the setting back
    ScriptingImplementation originalBackend = PlayerSettings.GetScriptingBackend(group);
    bool backendChanged = false;
    if (originalBackend == ScriptingImplementation.IL2CPP && !CanUseIl2Cpp(target))
    {
      Debug.LogWarning("[CLI Build] IL2CPP cannot build " + target + " on this machine with this Unity version. Building with Mono instead.");
      PlayerSettings.SetScriptingBackend(group, ScriptingImplementation.Mono2x);
      backendChanged = true;
    }

    try
    {
      // 6. Build and check the result
#if UNITY_2018_1_OR_NEWER
      BuildReport report = BuildPipeline.BuildPlayer(options);
      if (report.summary.result == BuildResult.Succeeded)
      {
        Debug.Log("[CLI Build] SUCCESS: " + target + " " + buildType + " build completed. Output: " + report.summary.outputPath);
        return true;
      }
      Debug.LogError("[CLI Build] FAILED: " + target + " " + buildType + " build result " + report.summary.result + " with " + report.summary.totalErrors + " error(s).");
      return false;
#else
      // Unity 2017.x returns a string instead of a BuildReport: empty on success, otherwise
      // an error message. It also returns "N errors" when a build finished but logged errors
      // along the way (for example "RenderTexture.Create failed" under -nographics), so a
      // build that wrote its player is still treated as a success.
      string error = BuildPipeline.BuildPlayer(options);
      if (string.IsNullOrEmpty(error))
      {
        Debug.Log("[CLI Build] SUCCESS: " + target + " " + buildType + " build completed. Output: " + outputPath);
        return true;
      }
      if (PlayerExists(target, outputPath))
      {
        Debug.LogWarning("[CLI Build] Unity reported '" + error + "' but the player was written. Check the errors above.");
        Debug.Log("[CLI Build] SUCCESS: " + target + " " + buildType + " build completed. Output: " + outputPath);
        return true;
      }
      Debug.LogError("[CLI Build] FAILED: " + target + " " + buildType + " build: " + error);
      return false;
#endif
    }
    finally
    {
      if (backendChanged)
      {
        PlayerSettings.SetScriptingBackend(group, originalBackend);
      }
    }
  }

  private static bool TryGetTarget(string name, out BuildTarget target, out BuildTargetGroup group)
  {
    switch (name.ToLowerInvariant())
    {
      case "win64":
      case "standalonewindows64":
        target = BuildTarget.StandaloneWindows64;
        group = BuildTargetGroup.Standalone;
        return true;
      case "linux64":
      case "standalonelinux64":
        target = BuildTarget.StandaloneLinux64;
        group = BuildTargetGroup.Standalone;
        return true;
      case "webgl":
        target = BuildTarget.WebGL;
        group = BuildTargetGroup.WebGL;
        return true;
      case "android":
        target = BuildTarget.Android;
        group = BuildTargetGroup.Android;
        return true;
      case "windowsstoreapps":
      case "wsaplayer":
      case "uwp":
        target = BuildTarget.WSAPlayer;
        group = BuildTargetGroup.WSA;
        return true;
      default:
        target = BuildTarget.NoTarget;
        group = BuildTargetGroup.Unknown;
        return false;
    }
  }

  // IL2CPP for Windows players only builds on a Windows machine. IL2CPP for Linux players
  // only exists from Unity 2019.3, and builds on a Linux machine. WebGL is always IL2CPP.
  private static bool CanUseIl2Cpp(BuildTarget target)
  {
    switch (target)
    {
      case BuildTarget.StandaloneWindows64:
        return Application.platform == RuntimePlatform.WindowsEditor;
      case BuildTarget.StandaloneLinux64:
#if UNITY_2019_3_OR_NEWER
        return Application.platform == RuntimePlatform.LinuxEditor;
#else
        return false;
#endif
      default:
        return true;
    }
  }

  private static bool PlayerExists(BuildTarget target, string outputPath)
  {
    if (target == BuildTarget.WebGL)
    {
      return File.Exists(Path.Combine(outputPath, "index.html"));
    }
    if (target == BuildTarget.WSAPlayer)
    {
      // UWP builds write a Visual Studio solution, not a player
      return Directory.Exists(outputPath) && Directory.GetFiles(outputPath, "*.sln").Length > 0;
    }
    return File.Exists(outputPath);
  }

  private static string GetDefaultBinaryPath(string baseDir, BuildTarget target, string productName)
  {
    switch (target)
    {
      case BuildTarget.StandaloneWindows64:
        return Path.Combine(baseDir, productName + ".exe");
      case BuildTarget.StandaloneLinux64:
        return Path.Combine(baseDir, productName + ".x86_64");
      case BuildTarget.WebGL:
        return baseDir; // WebGL outputs a folder containing index.html and Build files
      case BuildTarget.Android:
        return Path.Combine(baseDir, productName + ".apk");
      case BuildTarget.WSAPlayer:
        return baseDir; // Unity writes a Visual Studio solution into this folder
      default:
        return Path.Combine(baseDir, productName);
    }
  }

  private static void ConfigurePlatform(BuildTarget target)
  {
    if (target == BuildTarget.Android)
    {
      // Unity 2017.4 and 2018.2 can't download the Android SDK and JDK themselves, so take
      // them from the agent's environment when it sets them.
      // The UNITY_ variables win, so an agent can keep a newer toolchain in ANDROID_SDK_ROOT and
      // JAVA_HOME for other jobs and give this older Unity the versions it supports.
      SetEditorPathFromEnvironment("AndroidSdkRoot", "UNITY_ANDROID_SDK_ROOT", "ANDROID_SDK_ROOT");
      SetEditorPathFromEnvironment("JdkPath", "UNITY_JAVA_HOME", "JAVA_HOME");
      SetEditorPathFromEnvironment("AndroidNdkRoot", "UNITY_ANDROID_NDK_ROOT", "ANDROID_NDK_ROOT");
      ConfigureAndroidSigning();
    }
    else if (target == BuildTarget.WSAPlayer)
    {
      // The lab's UWP projects all run on HoloLens. Set by name, because these settings were
      // renamed or retired in newer Unity versions and must not stop this script compiling there.
      SetEditorUserBuildSetting("wsaSubtarget", "HoloLens");
      SetEditorUserBuildSetting("wsaUWPBuildType", "D3D");
    }
  }

  // Uses the first of the variables that is set.
  private static void SetEditorPathFromEnvironment(string editorPref, params string[] variables)
  {
    foreach (string variable in variables)
    {
      string value = Environment.GetEnvironmentVariable(variable);
      if (!string.IsNullOrEmpty(value))
      {
        Debug.Log("[CLI Build] Using " + variable + " for " + editorPref + ": " + value);
        EditorPrefs.SetString(editorPref, value);
        return;
      }
    }
  }

  // Signs with the project's keystore when the job provides its passwords
  // (ANDROID_KEYSTORE_PASS and ANDROID_KEYALIAS_PASS, for example from Jenkins credentials).
  // Otherwise builds a debug-signed APK, which installs fine for demos, instead of failing
  // on a keystore that isn't on the agent or has no password.
  private static void ConfigureAndroidSigning()
  {
    string keystore = PlayerSettings.Android.keystoreName;
    if (string.IsNullOrEmpty(keystore))
    {
      return;
    }
    string keystorePass = Environment.GetEnvironmentVariable("ANDROID_KEYSTORE_PASS");
    string aliasPass = Environment.GetEnvironmentVariable("ANDROID_KEYALIAS_PASS");
    if (File.Exists(keystore) && !string.IsNullOrEmpty(keystorePass) && !string.IsNullOrEmpty(aliasPass))
    {
      PlayerSettings.Android.keystorePass = keystorePass;
      PlayerSettings.Android.keyaliasPass = aliasPass;
      Debug.Log("[CLI Build] Signing the APK with " + keystore);
      return;
    }
    Debug.LogWarning("[CLI Build] The keystore " + keystore + " is missing or has no password in this job, so the APK is debug-signed.");
    PlayerSettings.Android.keystoreName = "";
    PlayerSettings.Android.keyaliasName = "";
  }

  private static void SetEditorUserBuildSetting(string property, string enumValue)
  {
    System.Reflection.PropertyInfo info = typeof(EditorUserBuildSettings).GetProperty(property,
      System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
    if (info == null || !info.CanWrite || !info.PropertyType.IsEnum)
    {
      Debug.LogWarning("[CLI Build] EditorUserBuildSettings." + property + " doesn't exist in this Unity version. Leaving it as the project has it.");
      return;
    }
    try
    {
      info.SetValue(null, Enum.Parse(info.PropertyType, enumValue), null);
      Debug.Log("[CLI Build] EditorUserBuildSettings." + property + " = " + enumValue);
    }
    catch (ArgumentException)
    {
      Debug.LogWarning("[CLI Build] EditorUserBuildSettings." + property + " has no value '" + enumValue + "' in this Unity version. Leaving it as the project has it.");
    }
  }

  private static string GetCommandLineArgument(string flag)
  {
    string[] args = Environment.GetCommandLineArgs();
    for (int i = 0; i < args.Length; i++)
    {
      if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
      {
        return args[i + 1];
      }
    }
    return null;
  }

  private static bool HasCommandLineFlag(string flag)
  {
    string[] args = Environment.GetCommandLineArgs();
    foreach (string arg in args)
    {
      if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase))
      {
        return true;
      }
    }
    return false;
  }
}
