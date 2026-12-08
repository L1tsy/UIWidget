#!/usr/bin/env bash
set -e

BIN_DIR="$HOME/.local/bin"
BIN_PATH="$BIN_DIR/uiwidget"
APP_DIR="$HOME/.local/share/applications"
AUTOSTART_DIR="$HOME/.config/autostart"
DESKTOP_FILE="$APP_DIR/uiwidget.desktop"
AUTOSTART_FILE="$AUTOSTART_DIR/uiwidget.desktop"
DOWNLOAD_URL="https://github.com/L1tsy/UIWidget/releases/latest/download/UIWidget-linux-x64"

if [ "${1:-}" = "--uninstall" ]; then
  pkill -f "$BIN_PATH" 2>/dev/null || true
  rm -f "$BIN_PATH" "$DESKTOP_FILE" "$AUTOSTART_FILE"
  echo "UI Widget удалён."
  exit 0
fi

echo "==> Установка UI Widget для Linux..."

# Install optional helpers (playerctl for mini-player, upower for BT battery, xdotool for X11 screen time)
if command -v pacman >/dev/null 2>&1; then
  echo "==> Обнаружен Arch / CachyOS (pacman)"
  sudo pacman -S --needed --noconfirm playerctl upower xdotool </dev/tty || true
elif command -v apt-get >/dev/null 2>&1; then
  echo "==> Обнаружен Debian / Ubuntu (apt)"
  (sudo apt-get update -qq && sudo apt-get install -y playerctl upower xdotool) </dev/tty || true
elif command -v dnf >/dev/null 2>&1; then
  echo "==> Обнаружен Fedora (dnf)"
  sudo dnf install -y playerctl upower xdotool </dev/tty || true
fi

mkdir -p "$BIN_DIR" "$APP_DIR" "$AUTOSTART_DIR"

pkill -f "$BIN_PATH" 2>/dev/null || true

echo "==> Скачивание UIWidget-linux-x64..."
curl -fL "$DOWNLOAD_URL" -o "$BIN_PATH"
chmod +x "$BIN_PATH"

cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=UI Widget
Comment=Desktop widget with battery, screen time and mini-player
Exec=$BIN_PATH
Terminal=false
Categories=Utility;
StartupNotify=false
EOF

cp "$DESKTOP_FILE" "$AUTOSTART_FILE"

echo "==> Запуск UI Widget..."
nohup "$BIN_PATH" >/dev/null 2>&1 &

echo "Готово! UI Widget установлен в $BIN_PATH, добавлен в меню приложений и автозапуск."
