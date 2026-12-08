#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="${HOME}/.local/opt/quiettube"
BIN_DIR="${HOME}/.local/bin"
APP_MENU_DIR="${HOME}/.local/share/applications"

command -v dotnet >/dev/null 2>&1 || {
  echo "dotnet SDK is missing. Install it with: sudo pacman -S dotnet-sdk" >&2
  exit 1
}
command -v mpv >/dev/null 2>&1 || {
  echo "mpv is missing. Install it with: sudo pacman -S mpv" >&2
  exit 1
}
command -v yt-dlp >/dev/null 2>&1 || {
  echo "yt-dlp is missing. Install it with: sudo pacman -S yt-dlp" >&2
  exit 1
}

mkdir -p "${APP_DIR}" "${BIN_DIR}" "${APP_MENU_DIR}"

dotnet publish "${ROOT}/QuietTube.csproj" \
  --configuration Release \
  --output "${APP_DIR}" \
  --no-self-contained

cat > "${BIN_DIR}/quiettube" <<'LAUNCHER'
#!/usr/bin/env bash
set -euo pipefail
export GDK_BACKEND=x11
exec dotnet "${HOME}/.local/opt/quiettube/QuietTube.dll" "$@"
LAUNCHER
chmod +x "${BIN_DIR}/quiettube"

install -m 644 "${ROOT}/packaging/quiettube.desktop" "${APP_MENU_DIR}/quiettube.desktop"

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "${APP_MENU_DIR}" >/dev/null 2>&1 || true
fi

echo
echo "QuietTube installed. Make sure ${BIN_DIR} is on your PATH."
echo "Launch it with: quiettube"
