#!/bin/bash
# Helpers deploy-ships.sh sends to the server (with `declare -f`) and test-deploy-ships.sh runs
# locally. Values are passed as arguments to shell functions, never to another program, so a key
# never shows in `ps`.

# set_env_line FILE NAME VALUE: sets NAME=VALUE in an environment file (systemd EnvironmentFile),
# keeping every other line; the file stays mode 600.
set_env_line() {
  local file=$1 name=$2 value=$3 tmp
  tmp=$(umask 077 && mktemp "${file}.XXXXXX")
  if [ -f "$file" ]; then
    grep -v "^${name}=" "$file" > "$tmp" || true
  fi
  printf '%s=%s\n' "$name" "$value" >> "$tmp"
  chmod 600 "$tmp"
  mv -f "$tmp" "$file"
}

# set_ini_section FILE SECTION KEY VALUE: makes FILE's [SECTION] hold just KEY = VALUE, keeping the
# rest of the file; a new file is mode 644 (owner and mode of an existing one are kept).
set_ini_section() {
  local file=$1 section=$2 key=$3 value=$4 tmp
  tmp=$(mktemp "${file}.XXXXXX")
  if [ -f "$file" ]; then
    awk -v s="[$section]" '
      /^[[:space:]]*\[/ { t = $0; gsub(/[[:space:]]/, "", t); skip = (t == s) }
      !skip { print }' "$file" > "$tmp"
    chown --reference="$file" "$tmp" 2>/dev/null || true
    chmod --reference="$file" "$tmp" 2>/dev/null || chmod "$(stat -f %Lp "$file")" "$tmp"
  else
    chmod 644 "$tmp"
  fi
  printf '[%s]\n%s = %s\n' "$section" "$key" "$value" >> "$tmp"
  mv -f "$tmp" "$file"
}
