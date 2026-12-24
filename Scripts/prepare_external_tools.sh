#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
EXTERNAL_ROOT="${1:-$ROOT/External}"
BIN="$EXTERNAL_ROOT/bin"
SRC="$EXTERNAL_ROOT/src"
NCPU="$(sysctl -n hw.ncpu 2>/dev/null || echo 2)"
PMP_COMMIT="58283eee4749553345bf4eed74c87c889b03e06c"
MESH2HRTF_COMMIT="e45d0436a6fbeca3db13828cbae23ca109225be3"
GRADING_COMMIT="0bebaaeaf2785ab823dff65523712ceba042e8c0"

export MACOSX_DEPLOYMENT_TARGET="14.0"

mkdir -p "$BIN" "$SRC"

supports_deployment_target() {
  [[ "$(uname -s)" != "Darwin" ]] || otool -l "$1" | grep -E "minos $MACOSX_DEPLOYMENT_TARGET\$" >/dev/null
}

NUMCALC_NEEDS_BUILD=true
if [[ -x "$BIN/NumCalc" && -s "$SRC/Mesh2HRTF/VERSION" && -s "$SRC/Mesh2HRTF/mesh2hrtf/Mesh2Input/mesh2input.py" ]] && [[ -f "$BIN/NumCalc.source-commit" ]] && grep -q -- "$MESH2HRTF_COMMIT" "$BIN/NumCalc.source-commit" && "$BIN/NumCalc" -h 2>/dev/null | grep -q -- "-adapt_fmmlength" && supports_deployment_target "$BIN/NumCalc"; then
  NUMCALC_NEEDS_BUILD=false
fi

if [[ "$NUMCALC_NEEDS_BUILD" == true ]]; then
  MESH2HRTF_SRC="$SRC/Mesh2HRTF"
  if [[ ! -d "$MESH2HRTF_SRC" ]]; then
    git clone --depth 1 https://github.com/Any2HRTF/Mesh2HRTF.git "$MESH2HRTF_SRC"
  fi
  if [[ ! -d "$MESH2HRTF_SRC/.git" ]]; then
    echo "Mesh2HRTF source checkout is not a Git repository: $MESH2HRTF_SRC"
    exit 1
  fi
  if ! git -C "$MESH2HRTF_SRC" cat-file -e "$MESH2HRTF_COMMIT^{commit}" 2>/dev/null; then
    git -C "$MESH2HRTF_SRC" fetch --depth 1 origin "$MESH2HRTF_COMMIT"
  fi
  git -C "$MESH2HRTF_SRC" checkout --detach "$MESH2HRTF_COMMIT"
  rm -f "$MESH2HRTF_SRC/mesh2hrtf/NumCalc/bin/NumCalc"
  mkdir -p "$MESH2HRTF_SRC/mesh2hrtf/NumCalc/bin"
  make -C "$MESH2HRTF_SRC/mesh2hrtf/NumCalc/src" clean || true
  make -C "$MESH2HRTF_SRC/mesh2hrtf/NumCalc/src"
  cp "$MESH2HRTF_SRC/mesh2hrtf/NumCalc/bin/NumCalc" "$BIN/NumCalc"
  chmod +x "$BIN/NumCalc"
  printf "%s\n" "$MESH2HRTF_COMMIT" > "$BIN/NumCalc.source-commit"
fi

GRADING_NEEDS_BUILD=true
if [[ -x "$BIN/hrtf_mesh_grading" && -f "$BIN/libpmp.1.2.1.dylib" && -f "$SRC/hrtf_mesh_grading/LICENSE" && -f "$SRC/hrtf_mesh_grading/pmp-library/LICENSE.txt" ]] && [[ -f "$BIN/hrtf_mesh_grading.source-commit" ]] && grep -q -- "$GRADING_COMMIT $PMP_COMMIT" "$BIN/hrtf_mesh_grading.source-commit" && supports_deployment_target "$BIN/hrtf_mesh_grading" && supports_deployment_target "$BIN/libpmp.1.2.1.dylib"; then
  GRADING_NEEDS_BUILD=false
fi

if [[ "$GRADING_NEEDS_BUILD" == true ]]; then
  GRADING_SRC="$SRC/hrtf_mesh_grading"
  if [[ ! -d "$GRADING_SRC" ]]; then
    git clone https://github.com/cg-tub/hrtf_mesh_grading.git "$GRADING_SRC"
  fi
  if ! git -C "$GRADING_SRC" cat-file -e "$GRADING_COMMIT^{commit}" 2>/dev/null; then
    git -C "$GRADING_SRC" fetch origin "$GRADING_COMMIT"
  fi
  git -C "$GRADING_SRC" checkout --detach "$GRADING_COMMIT"
  PMP_DIR="$GRADING_SRC/pmp-library"
  if [[ ! -f "$PMP_DIR/CMakeLists.txt" ]]; then
    rm -rf "$PMP_DIR"
    git clone --recursive https://github.com/cg-tub/pmp-library.git "$PMP_DIR"
    git -C "$PMP_DIR" checkout "$PMP_COMMIT"
    git -C "$PMP_DIR" submodule update --init --recursive
  fi
  if [[ ! -f "$PMP_DIR/CMakeLists.txt" ]]; then
    echo "pmp-library checkout is missing CMakeLists.txt"
    exit 1
  fi
  if command -v cmake >/dev/null 2>&1; then
    CMAKE=(cmake)
  elif command -v uvx >/dev/null 2>&1; then
    CMAKE=(uvx --from cmake cmake)
  elif command -v uv >/dev/null 2>&1; then
    CMAKE=(uv tool run --from cmake cmake)
  else
    echo "cmake or uvx is required to build hrtf_mesh_grading"
    exit 1
  fi
  "${CMAKE[@]}" -S "$PMP_DIR" -B "$PMP_DIR/build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_DEPLOYMENT_TARGET="$MACOSX_DEPLOYMENT_TARGET" -DCMAKE_POLICY_VERSION_MINIMUM=3.5 -Wno-dev
  "${CMAKE[@]}" --build "$PMP_DIR/build" --config Release --target hrtf_mesh_grading --parallel "$NCPU"
  cp "$PMP_DIR/build/hrtf_mesh_grading" "$BIN/hrtf_mesh_grading"
  if [[ -f "$PMP_DIR/build/libpmp.1.2.1.dylib" ]]; then
    cp "$PMP_DIR/build/libpmp.1.2.1.dylib" "$BIN/libpmp.1.2.1.dylib"
    ln -sf libpmp.1.2.1.dylib "$BIN/libpmp.dylib"
  fi
  chmod +x "$BIN/hrtf_mesh_grading"
  printf "%s %s\n" "$GRADING_COMMIT" "$PMP_COMMIT" > "$BIN/hrtf_mesh_grading.source-commit"
fi

if [[ "$(uname -s)" == "Darwin" && -x "$BIN/hrtf_mesh_grading" && -f "$BIN/libpmp.1.2.1.dylib" ]]; then
  if otool -L "$BIN/hrtf_mesh_grading" | grep -q "@rpath/libpmp.1.2.1.dylib"; then
    install_name_tool -change "@rpath/libpmp.1.2.1.dylib" "@loader_path/libpmp.1.2.1.dylib" "$BIN/hrtf_mesh_grading"
    codesign --force --sign - "$BIN/hrtf_mesh_grading"
  fi
fi

echo "$BIN"
