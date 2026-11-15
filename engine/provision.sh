#!/bin/sh
# Runs once inside a fresh Alpine Linux, at build time, to turn it into Dockside's engine.
# Everything installed here is open source (Docker Engine is the "moby" project, Apache-2.0).
set -e

apk update
apk add --no-cache docker docker-cli-compose docker-cli-buildx git ca-certificates

mkdir -p /etc/docker /opt/dockside/src

# Cap each app's log so a chatty app can't fill the disk.
cat > /etc/docker/daemon.json <<'EOF'
{
  "log-driver": "json-file",
  "log-opts": { "max-size": "10m", "max-file": "3" }
}
EOF

# /mnt/c stays on (apps can use folders on the PC); Linux-to-Windows program launching is off.
cat > /etc/wsl.conf <<'EOF'
[automount]
enabled = true

[interop]
enabled = false
appendWindowsPath = false

[user]
default = root
EOF

# Dockside keeps this running; when it ends, the engine is off.
cat > /usr/local/bin/dockside-engine <<'EOF'
#!/bin/sh
exec dockerd > /var/log/dockerd.log 2>&1
EOF
chmod +x /usr/local/bin/dockside-engine

echo "$1" > /etc/dockside-engine
rm -rf /var/cache/apk/*
docker --version
docker compose version
