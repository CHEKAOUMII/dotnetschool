#!/usr/bin/env bash
set -euo pipefail
umask 077

source_dir=$(cd -- "$(dirname -- "$0")" && pwd)
app_dir="$HOME/.local/share/pencil2-shared-student-prototype"
unit_dir="$HOME/.config/systemd/user"
install -d -m 700 "$app_dir"
mkdir -p -- "$unit_dir"

exec 9<"$app_dir"
flock -x 9

sudo -n env DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get install -y --no-install-recommends python3-psycopg2
admin=(sudo -n -u postgres psql -XAt -v ON_ERROR_STOP=1 -d postgres)
owner=$("${admin[@]}" -c "SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = 'school_app_prototype'")
role=$("${admin[@]}" -c "SELECT rolname FROM pg_roles WHERE rolname = 'pencil2_prototype'")
if [[ -n "$owner" && "$owner" != pencil2_prototype ]]; then
    printf '%s\n' 'The prototype database has an unexpected owner.' >&2
    exit 1
fi

passfile="$app_dir/postgresql.pgpass"
if [[ ! -e "$passfile" && ! -L "$passfile" ]]; then
    if [[ -n "$role" || -n "$owner" ]]; then
        printf '%s\n' 'The prototype database or role already exists without a password file.' >&2
        exit 1
    fi
    password=$(openssl rand -hex 32)
    (set -o noclobber; printf '127.0.0.1:5432:school_app_prototype:pencil2_prototype:%s\n' "$password" > "$passfile")
fi
test -f "$passfile" && test ! -L "$passfile" && test -O "$passfile" && test "$(stat -c '%a' "$passfile")" = 600 || exit 1
IFS= read -r entry < "$passfile"
if [[ ! "$entry" =~ ^127\.0\.0\.1:5432:school_app_prototype:pencil2_prototype:[0-9a-f]{64}$ ]]; then
    printf '%s\n' 'The prototype password file has an unexpected entry.' >&2
    exit 1
fi
if [[ -z "$role" ]]; then
    password=${entry##*:}
    printf '%s\n%s\n' "$password" "$password" | "${admin[@]}" --single-transaction \
        -c 'CREATE ROLE pencil2_prototype LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS' \
        -c '\password pencil2_prototype'
fi
unset password entry
if [[ -z "$owner" ]]; then
    sudo -n -u postgres createdb --owner=pencil2_prototype school_app_prototype
fi
"${admin[@]}" -c 'REVOKE CONNECT ON DATABASE school_app_prototype FROM PUBLIC'
install -m 600 "$source_dir/server.py" "$app_dir/server.py"

cat > "$unit_dir/pencil2-shared-student-prototype.service" <<'UNIT'
[Unit]
Description=Pencil2 shared student record prototype

[Service]
ExecStart=/usr/bin/python3 %h/.local/share/pencil2-shared-student-prototype/server.py
Environment=PGPASSFILE=%h/.local/share/pencil2-shared-student-prototype/postgresql.pgpass
Restart=on-failure
RestartSec=5

[Install]
WantedBy=default.target
UNIT

systemctl --user daemon-reload
systemctl --user enable pencil2-shared-student-prototype.service
systemctl --user restart pencil2-shared-student-prototype.service
curl -fsS --retry 5 --retry-connrefused --retry-delay 1 http://127.0.0.1:9081/student
printf '\n'
