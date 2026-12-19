#!/usr/bin/env bash
# Compiles Kerbintelligence against the KSP install's own Managed assemblies (mscorlib included),
# so the output targets exactly the runtime KSP 1.12.5 loads. Usage: build/build.sh <KSP_Managed_dir> [out_dir]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MANAGED="${1:?path to KSP_x64_Data/Managed}"
OUT="${2:-$ROOT/out/GameData/Kerbintelligence/Plugins}"
CSC="dotnet $(ls -d /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1 || echo csc.dll)"
mkdir -p "$OUT"
COMMON="-nologo -noconfig -nostdlib+ -langversion:7.3 -optimize+ -debug:portable -deterministic+ -warn:4 -nowarn:1591"
FW="-r:$MANAGED/mscorlib.dll -r:$MANAGED/System.dll -r:$MANAGED/System.Core.dll"

$CSC $COMMON -target:library -out:"$OUT/Kerbintelligence.Core.dll" $FW \
  $(find "$ROOT/src/Kerbintelligence.Core" -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*' | sort)

if [ "${CORE_ONLY:-0}" = "1" ]; then exit 0; fi

KSPREFS=""
for a in Assembly-CSharp Assembly-CSharp-firstpass UnityEngine UnityEngine.CoreModule UnityEngine.IMGUIModule \
         UnityEngine.InputLegacyModule UnityEngine.UnityWebRequestModule UnityEngine.TextRenderingModule \
         UnityEngine.ImageConversionModule UnityEngine.AnimationModule UnityEngine.PhysicsModule UnityEngine.UI KSPAssets; do
  KSPREFS="$KSPREFS -r:$MANAGED/$a.dll"
done
$CSC $COMMON -target:library -out:"$OUT/Kerbintelligence.dll" $FW $KSPREFS -r:"$OUT/Kerbintelligence.Core.dll" \
  $(find "$ROOT/src/Kerbintelligence" -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*' | sort)
echo "Built into $OUT"
