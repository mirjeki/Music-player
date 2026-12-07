#!/usr/bin/env bash
# Builds the release APK and copies it to apk/MusicPlayer.apk.
# Needs: .NET 10 SDK with the "android" workload (dotnet workload install android),
#        the Android SDK (platform 36 + build-tools), and a JDK 17+.
set -euo pipefail
cd "$(dirname "$0")"

args=(-c Release)
[[ -n "${ANDROID_HOME:-}" ]] && args+=("-p:AndroidSdkDirectory=$ANDROID_HOME")
[[ -n "${JAVA_HOME:-}" ]] && args+=("-p:JavaSdkDirectory=$JAVA_HOME")

dotnet build src/MusicPlayer/MusicPlayer.csproj "${args[@]}"

mkdir -p apk
cp src/MusicPlayer/bin/Release/net10.0-android/com.mirjeki.musicplayer-Signed.apk apk/MusicPlayer.apk
echo "Built apk/MusicPlayer.apk"
