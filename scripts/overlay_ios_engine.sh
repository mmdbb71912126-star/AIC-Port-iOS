#!/usr/bin/env bash
set -euo pipefail

# Overlay the official iOS-variant UnityEngine.*.dll onto the patched managed
# assemblies before IL2CPP conversion, and put StreamingAssets where iOS expects it.
#
# 1) The game package was built for macOS, so its Data/Managed folder contains the
#    macOS flavours of UnityEngine.*.dll. Those lack iOS-only scripting members
#    that the iOS playback engine calls through the scripting bridge at startup,
#    e.g. UnityEngine.AudioSettings/Mobile::InvokeOnMuteStateChanged (macOS build
#    only has the add_/remove_ event accessors). Without the iOS method,
#    -[UnityAppController startUnity:] crashes in il2cpp::vm::Method::GetParamCount
#    (null MethodInfo) while resolving the mute-state callback.
#
# 2) The game checks <Application.streamingAssetsPath>/mti_shader.dat at startup
#    (XX.IN.checkLocalFileAvailable). On macOS that is Data/StreamingAssets, but on
#    iOS it is <App>/Data/Raw so the check fails with the "Unable to read local
#    files" scene unless the folder is named Raw.
#
# The Unity iOS Support package ships the correct assemblies under
# iOSSupport/Variations/il2cpp/Releasearm64_managed. The same package is the
# playback engine downloaded by scripts/build-ios.sh, so we extract it into the
# same /tmp/aic_ios_build/playback_engine directory that build-ios.sh reuses.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK_DIR="/tmp/aic_ios_build"
EXTRACT_DIR="${WORK_DIR}/playback_engine"
PKG_FILE="${WORK_DIR}/UnitySetup-iOS-Support.pkg"
UNITY_VERSION="2022.3.62f2"
CHANGESET="7670c08855a9"
PKG_URL="https://download.unity3d.com/download_unity/${CHANGESET}/MacEditorTargetInstaller/UnitySetup-iOS-Support-for-Editor-${UNITY_VERSION}.pkg"

find_ios_managed() {
  find "${EXTRACT_DIR}" -type d -path "*/Variations/il2cpp/Releasearm64_managed" 2>/dev/null | head -n 1
}

IOS_MANAGED_DIR="$(find_ios_managed || true)"
if [[ -z "${IOS_MANAGED_DIR}" ]]; then
  mkdir -p "${WORK_DIR}"
  if [[ -d "${EXTRACT_DIR}" ]]; then
    # Cache entry exists but is incomplete - start clean so pkgutil can expand.
    rm -rf "${EXTRACT_DIR}"
  fi
  echo "[*] Downloading Unity iOS Support package to extract the iOS engine assemblies..."
  curl -fSL --retry 5 -o "${PKG_FILE}" "${PKG_URL}"
  echo "[*] Expanding pkg..."
  pkgutil --expand-full "${PKG_FILE}" "${EXTRACT_DIR}"
  PAYLOAD_FILE=$(find "${EXTRACT_DIR}" -name "Payload" -type f | head -n 1)
  if [[ -n "${PAYLOAD_FILE}" ]]; then
    PAYLOAD_DIR=$(dirname "${PAYLOAD_FILE}")
    (cd "${PAYLOAD_DIR}" && gunzip -c "${PAYLOAD_FILE}" | cpio -idmu)
  fi
  rm -f "${PKG_FILE}"
  IOS_MANAGED_DIR="$(find_ios_managed || true)"
fi

if [[ -z "${IOS_MANAGED_DIR}" ]]; then
  echo "::error::Releasearm64_managed iOS engine assemblies not found"
  exit 1
fi

echo "[*] Overlaying iOS engine managed assemblies from ${IOS_MANAGED_DIR}..."
cp -f "${IOS_MANAGED_DIR}"/UnityEngine*.dll "${ROOT_DIR}/PatchedManaged/"
if ! grep -q "InvokeOnMuteStateChanged" "${ROOT_DIR}/PatchedManaged/UnityEngine.AudioModule.dll"; then
  echo "::error::Overlay failed: InvokeOnMuteStateChanged missing from UnityEngine.AudioModule.dll"
  exit 1
fi
echo "[+] Overlaid $(ls "${IOS_MANAGED_DIR}"/UnityEngine*.dll | wc -l | tr -d ' ') iOS engine assemblies into PatchedManaged."

# Stage StreamingAssets under the iOS name (Data/Raw) that Application.streamingAssetsPath resolves to.
if [[ -d "${ROOT_DIR}/ConvertedData/StreamingAssets" ]]; then
  rm -rf "${ROOT_DIR}/ConvertedData/Raw"
  mv "${ROOT_DIR}/ConvertedData/StreamingAssets" "${ROOT_DIR}/ConvertedData/Raw"
  echo "[+] Renamed ConvertedData/StreamingAssets -> ConvertedData/Raw for iOS streamingAssetsPath."
elif [[ ! -d "${ROOT_DIR}/ConvertedData/Raw" ]]; then
  echo "::error::Neither ConvertedData/StreamingAssets nor ConvertedData/Raw exists"
  exit 1
fi

echo "[*] Rebuilding AIC.iOS touch overlay against iOS engine assemblies..."
dotnet build "${ROOT_DIR}/src/AIC.iOS.csproj" -c Release
