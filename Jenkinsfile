// Jenkinsfile template for Unity projects that must build on the Windows agent (no Build Profiles).
// Use it for projects the Linux agent can't build, for example ones that use the Vuforia built
// into Unity 2017.2 to 2019.2, or Wwise. Everything else should use the Linux templates.
// Builds the scenes enabled in File > Build Settings for each TARGET with
// Assets/Editor/CommandLineBuild.cs. See "Configuring a Legacy Unity Build Pipeline.docx".
//
// Windows agent notes:
// - Editors are at C:/Unity/Hub/Editor/<version>/Editor/Unity.exe. The version must be in
//   UNITY_INSTALLS in windows/Dockerfile of jenkins-images, with the modules your targets need.
//   Win64 (Mono) needs no module; IL2CPP needs windows-il2cpp from Unity 2019 on.
// - Win64 IL2CPP compiles with the Visual Studio Build Tools in the image. Unity versions older
//   than the Build Tools may not find them; switch the project to Mono if IL2CPP fails.
// - Unity writes its log to a file on Windows, so the Build step prints that file as it grows.
//
// VuforiaIoT: builds on the Windows agent because it uses the Vuforia 7.5 built into
// Unity 2018.2, which has no Linux editor module and no Linux or WebGL player. The agent
// image needs UNITY_INSTALLS entry 2018.2.21f1:a122f5dc316d:vuforia-ar,android (Win64 Mono needs
// no extra module). The CogsRobot submodule is the robot's firmware, not part of the
// Unity project, so the build doesn't fetch it.
// Android uses its own toolchain, not the agent's ANDROID_SDK_ROOT and JAVA_HOME (those are
// for newer Unity and Unreal): an Android SDK with the old "tools" package, platform 28 and
// build-tools 28.0.3, JDK 8, and NDK r16b (used only by IL2CPP). The pipeline hands them to
// Unity through UNITY_ANDROID_SDK_ROOT, UNITY_JAVA_HOME and UNITY_ANDROID_NDK_ROOT below.
// The agent image doesn't have them yet, so the Android cell fails until jenkins-images
// adds them. Without ANDROID_KEYSTORE_PASS and ANDROID_KEYALIAS_PASS the APK is debug-signed.
def buildDir(String target, String buildType) {
  def projectPrefix = (env.PROJECT_DIR == '.') ? '' : "${env.PROJECT_DIR}/"
  return "${projectPrefix}Builds/${target}/${buildType}"
}

// Unity writes its command line, sign-in included, into its log file. Jenkins hides the
// credentials in the console but not in archived files, so replace them with **** before the
// log is archived. If that fails, the log is deleted rather than archived with the sign-in.
def redactUnityLog(String logFile) {
  withCredentials([
    string(credentialsId: 'unity_license_serial', variable: 'UNITY_LICENSE_SERIAL'),
    usernamePassword(credentialsId: 'unity_license_user', usernameVariable: 'UNITY_USER', passwordVariable: 'UNITY_PASSWORD')
  ]) {
    withEnv(["UNITY_LOG=${logFile}"]) {
      powershell '''
        $log = Join-Path $env:WORKSPACE $env:UNITY_LOG
        if (-not (Test-Path $log)) { exit 0 }
        try {
          $text = [System.IO.File]::ReadAllText($log)
          foreach ($secret in @($env:UNITY_PASSWORD, $env:UNITY_LICENSE_SERIAL, $env:UNITY_USER)) {
            if ($secret) { $text = $text.Replace($secret, '****') }
          }
          [System.IO.File]::WriteAllText($log, $text)
        } catch {
          Remove-Item -Force -ErrorAction SilentlyContinue $log
          Write-Host "Could not remove the Unity sign-in from $($env:UNITY_LOG), so it was deleted instead of archived."
        }
      '''
    }
  }
}

pipeline {
  agent none
  environment {
    // Unity version of the project (ProjectSettings/ProjectVersion.txt)
    UNITY_VERSION = '2018.2.21f1'
    // Folder of the Unity project (the one with Assets and ProjectSettings),
    // relative to the repository root. '.' when the project is at the root.
    PROJECT_DIR = '.'
    // Android toolchain for this Unity version (see the header).
    UNITY_ANDROID_SDK_ROOT = 'C:/unity-android/sdk'
    UNITY_JAVA_HOME = 'C:/unity-android/jdk8'
    UNITY_ANDROID_NDK_ROOT = 'C:/unity-android/ndk/android-ndk-r16b'
  }
  options {
    // Declarative otherwise checks out on every stage that allocates an agent,
    // which would sync the project twice in each build cell. Checkout is done
    // explicitly in the Checkout stage instead.
    skipDefaultCheckout()

    // Keep archived artifacts only for the most recent build (Jenkins also always
    // keeps the last successful build's artifacts), but keep the build records,
    // including their console logs with the full Unity output, for the last 5 builds.
    buildDiscarder(logRotator(numToKeepStr: '5', artifactNumToKeepStr: '1'))
  }
  stages {
    stage("Build and test") {
      failFast true
      matrix {
        axes {
          axis {
            // Unity -buildTarget names.
            // Win64 builds the webcam preview; Android builds the released APK.
            // The Android cell needs the android module and an Android SDK and JDK 8 on
            // the agent, which the agent image doesn't have yet (see the header).
            name 'TARGET'
            values 'Win64', 'Android'
          }
          axis {
            // Add 'Development' to also build development players
            name 'BUILD_TYPE'
            values 'Release'
          }
          axis {
            name 'OS'
            values 'windows'
          }
        }
        // No agent at the matrix level: a matrix cell doesn't claim an
        // executor until the stage below has acquired the license lock.
        stages {
          stage("Licensed build") {
            options {
              // Stage-level options are applied BEFORE the stage's agent is
              // allocated, so cells queue for the lock on the controller
              // without holding an executor.
              lock('unity-license')
            }
            agent {
              label "${OS}"
            }
            stages {
              stage("Checkout") {
                steps {
                  checkout scm
                }
              }
              stage("Build") {
                steps {
                  // Fail a build that hangs (for example Unity waiting on a dialog or the license
                  // server) after 60 minutes, so it gives back the license lock and the agent.
                  // The timeout is here rather than in this stage's options so the time spent
                  // waiting for the lock doesn't count.
                  timeout(time: 60, unit: 'MINUTES') {
                    // Start from an empty output folder so files from earlier
                    // builds can't end up archived.
                    powershell "Remove-Item -Force -ErrorAction SilentlyContinue 'build-${TARGET}_${BUILD_TYPE}.log'"
                    powershell "Remove-Item -Recurse -Force -ErrorAction SilentlyContinue '${buildDir(TARGET, BUILD_TYPE)}'"

                    withCredentials([
                      string(
                        credentialsId: 'unity_license_serial',
                        variable: 'UNITY_LICENSE_SERIAL'
                      ),
                      usernamePassword(
                        credentialsId: 'unity_license_user',
                        usernameVariable: 'UNITY_USER',
                        passwordVariable: 'UNITY_PASSWORD'
                      )
                    ]) {
                      powershell '''
                      $ErrorActionPreference = 'Stop'
                      $unity = "C:/Unity/Hub/Editor/$env:UNITY_VERSION/Editor/Unity.exe"
                      if (-not (Test-Path $unity)) {
                        throw "Unity $env:UNITY_VERSION is not installed on this agent. Ask an admin to add it to the Windows worker image."
                      }
                      $log = Join-Path $env:WORKSPACE "build-$($env:TARGET)_$($env:BUILD_TYPE).log"
                      # -projectPath must be absolute: Unity 2017 rejects "-projectPath .".
                      $project = (Resolve-Path (Join-Path $env:WORKSPACE $env:PROJECT_DIR)).Path

                      $unityArgs = @(
                        '-username', $env:UNITY_USER,
                        '-password', $env:UNITY_PASSWORD,
                        '-serial', $env:UNITY_LICENSE_SERIAL,
                        '-batchmode',
                        '-nographics',
                        '-quit',
                        '-projectPath', $project,
                        '-buildTarget', $env:TARGET,
                        '-buildType', $env:BUILD_TYPE,
                        '-executeMethod', 'CommandLineBuild.Build',
                        '-logFile', $log
                      )
                      if ($env:BUILD_TYPE -eq 'Development') { $unityArgs += '-devBuild' }
                      # Quote each argument for the Windows command line, so passwords and
                      # paths with spaces or quotes reach Unity unchanged.
                      $argLine = ($unityArgs | ForEach-Object {
                        '"' + (($_ -replace '(\\\\*)"', '$1$1\\"') -replace '(\\\\+)$', '$1$1') + '"'
                      }) -join ' '

                      $psi = New-Object System.Diagnostics.ProcessStartInfo
                      $psi.FileName = $unity
                      $psi.Arguments = $argLine
                      $psi.UseShellExecute = $false
                      $p = [System.Diagnostics.Process]::Start($psi)

                      # Print the Unity log to the console as it grows, until Unity exits.
                      $pos = 0
                      while ($true) {
                        $exited = $p.HasExited
                        if (Test-Path $log) {
                          $fs = [System.IO.File]::Open($log, 'Open', 'Read', 'ReadWrite')
                          try {
                            [void]$fs.Seek($pos, 'Begin')
                            $text = (New-Object System.IO.StreamReader($fs)).ReadToEnd()
                            $pos = $fs.Position
                          } finally {
                            $fs.Dispose()
                          }
                          if ($text) { Write-Host -NoNewline $text }
                        }
                        if ($exited) { break }
                        Start-Sleep -Seconds 2
                      }
                      exit $p.ExitCode
                      '''
                    }
                  }
                }
                post {
                  always {
                    redactUnityLog("build-${TARGET}_${BUILD_TYPE}.log")
                    archiveArtifacts artifacts: "build-${TARGET}_${BUILD_TYPE}.log", allowEmptyArchive: true, fingerprint: true
                  }
                }
              }
              stage("Archive") {
                steps {
                  archiveArtifacts artifacts: "${buildDir(TARGET, BUILD_TYPE)}/**/*", allowEmptyArchive: false, fingerprint: true
                }
              }
            }
            post {
              cleanup {
                // Delete the whole workspace after every build, Unity's Library folder included,
                // so the agents don't run out of disk. cleanWs leaves the @tmp and @script folders
                // next to the workspace, so those are removed too. deleteDir runs on the agent itself,
                // so this works the same on Linux, macOS and Windows. A cleanup problem never fails the build.
                catchError(buildResult: 'SUCCESS', stageResult: 'SUCCESS') {
                  cleanWs(deleteDirs: true, notFailBuild: true)
                  dir("${env.WORKSPACE}@tmp") { deleteDir() }
                  dir("${env.WORKSPACE}@script") { deleteDir() }
                }
              }
            }
          }
        }
      }
    }
  }
}
