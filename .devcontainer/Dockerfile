# DxAudio Dev Container Dockerfile
# Based on the official .NET devcontainer image (same proven digest as NovaSharp)
# with PowerShell, Node.js LTS via the base image's NVM setup, and the MCP tooling.
# Prioritizes deterministic cold-cache reliability and fast cached rebuilds.

FROM mcr.microsoft.com/devcontainers/dotnet@sha256:7572080d1ce09283b8bc2504e3e88cab79dede5eb7e66973d544eea86c3fa216

# Use bash with pipefail so failed downloads in pipelines are surfaced.
SHELL ["/bin/bash", "-o", "pipefail", "-c"]

# Pinned uv release (provides uvx for the fetch/git MCP servers).
ARG UV_VERSION=0.13.12
ARG TARGETARCH

ENV DEBIAN_FRONTEND=noninteractive

# =============================================================================
# LAYER 1: Core system packages
# =============================================================================
# Includes Claude Code's Linux credential-isolation tools (bubblewrap, socat),
# Python for uvx-based MCP servers, and a dev-friendly CLI toolkit.
RUN set -eux; \
    # Base image may include a stale Yarn repo key; remove Yarn apt source since Yarn is not required.
    rm -f /etc/apt/sources.list.d/yarn.list /etc/apt/sources.list.d/yarn.list.save; \
    rm -f /etc/apt/trusted.gpg.d/yarn*.gpg /usr/share/keyrings/yarnkey.gpg; \
    printf 'Acquire::Retries "5";\n' > /etc/apt/apt.conf.d/99-dxaudio-retries; \
    printf 'Acquire::http::Timeout "30";\n' >> /etc/apt/apt.conf.d/99-dxaudio-retries; \
    printf 'Acquire::https::Timeout "30";\n' >> /etc/apt/apt.conf.d/99-dxaudio-retries; \
    apt-get update; \
    apt-get install -y --no-install-recommends \
        curl \
        ca-certificates \
        wget \
        unzip \
        gnupg \
        apt-transport-https \
        software-properties-common \
        # Development utilities
        ripgrep \
        jq \
        tree \
        htop \
        ncdu \
        fd-find \
        bat \
        fzf \
        zoxide \
        # Claude Code Linux sandbox support
        bubblewrap \
        socat \
        # Mono, which the DSP instruction build compiles against (#497)
        mono-runtime \
        libmono-system-core4.0-cil \
        # Python for uvx-launched MCP servers (fetch, git)
        python3 \
        python3-venv \
        python3-pip; \
    # Debian package names differ from expected command names.
    ln -sf /usr/bin/fdfind /usr/local/bin/fd; \
    ln -sf /usr/bin/batcat /usr/local/bin/bat; \
    apt-get clean; \
    rm -rf /var/lib/apt/lists/*

# =============================================================================
# LAYER 2: Install the same pinned PowerShell release on both architectures
# =============================================================================
RUN POWERSHELL_VERSION="7.7.0" \
    && case "${TARGETARCH}" in \
        amd64) POWERSHELL_ARCH="x64"; POWERSHELL_SHA256="c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb" ;; \
        arm64) POWERSHELL_ARCH="arm64"; POWERSHELL_SHA256="e59c89776eaa59790d44b3edd14277435225ab08b6e7603763101b89de83d935" ;; \
        *) echo "Unsupported TARGETARCH: ${TARGETARCH}" >&2; exit 1 ;; \
    esac \
    && curl -fsSL "https://github.com/PowerShell/PowerShell/releases/download/v${POWERSHELL_VERSION}/powershell-${POWERSHELL_VERSION}-linux-${POWERSHELL_ARCH}.tar.gz" --retry 4 --connect-timeout 30 -o /tmp/powershell.tar.gz \
    && echo "${POWERSHELL_SHA256}  /tmp/powershell.tar.gz" | sha256sum -c - \
    && mkdir -p /opt/microsoft/powershell/7 \
    && tar -xzf /tmp/powershell.tar.gz -C /opt/microsoft/powershell/7 \
    && chmod +x /opt/microsoft/powershell/7/pwsh \
    && ln -sf /opt/microsoft/powershell/7/pwsh /usr/local/bin/pwsh \
    && rm /tmp/powershell.tar.gz \
    && pwsh -NoLogo -NoProfile -Command '$PSVersionTable.PSVersion.ToString()'

# =============================================================================
# Pinned .NET SDK for package analysis (see .net-tests/global.json)
# =============================================================================
RUN set -eux; \
    case "$(dpkg --print-architecture)" in \
        amd64) sdk_arch=x64; sdk_hash=577d0eb17fec33d029104c5c63a1ab0accc3e28776274abef2218dbac5af18d2109b5406d26b31d76f5c245215e3ba0926a94c20246c672c41847c9e1eb1dc50 ;; \
        arm64) sdk_arch=arm64; sdk_hash=3533a3869da219cac45c567aadac3d8e96cdf1c6a04fe1c1d5fdeefea5d45af8424488f0144730d11b4a751f7ad546fb11e4c2b2725cd8401efee726711f8f11 ;; \
        *) exit 1 ;; \
    esac; \
    wget -q --tries=5 --waitretry=2 --timeout=45 "https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.404/dotnet-sdk-10.0.404-linux-${sdk_arch}.tar.gz" -O /tmp/dxaudio-dotnet.tar.gz; \
    echo "${sdk_hash}  /tmp/dxaudio-dotnet.tar.gz" | sha512sum -c -; \
    mkdir -p /opt/dxaudio-dotnet; \
    tar -xzf /tmp/dxaudio-dotnet.tar.gz -C /opt/dxaudio-dotnet; \
    rm /tmp/dxaudio-dotnet.tar.gz
ENV PATH="/opt/dxaudio-dotnet:${PATH}"

# =============================================================================
# LAYER 3: uv from PyPI (pinned)
# Provides uvx for mcp-server-fetch and mcp-server-git. PyPI is used instead
# of GitHub release tarballs because GitHub's CDN edges intermittently serve
# stale 404s to build networks; PyPI wheels carry the same pinned binaries.
# =============================================================================
RUN set -eux; \
    python3 -m pip install --no-cache-dir --break-system-packages "uv==${UV_VERSION}"; \
    uv --version; \
    uvx --version

# =============================================================================
# ENVIRONMENT CONFIGURATION
# =============================================================================
ENV DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_USE_POLLING_FILE_WATCHER=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true \
    DOTNET_NOLOGO=true \
    NVM_DIR=/usr/local/share/nvm \
    NVM_SYMLINK_CURRENT=true \
    NPM_CONFIG_FETCH_RETRIES=5 \
    NPM_CONFIG_FETCH_RETRY_MINTIMEOUT=20000 \
    NPM_CONFIG_FETCH_RETRY_MAXTIMEOUT=120000 \
    NPM_CONFIG_FETCH_TIMEOUT=300000 \
    NPM_CONFIG_FUND=false \
    NPM_CONFIG_UPDATE_NOTIFIER=false

# The user prefix leads PATH so the self-updating Antigravity CLI and the
# lifecycle's npm installs win over any system copy.
ENV PATH=/home/vscode/.local/bin:/usr/local/share/nvm/current/bin:${PATH}

# =============================================================================
# LAYER 4: Antigravity CLI (native single binary, not an npm package).
# Install the vendor manifest's latest payload for the target architecture
# with sha512 verification, into the user-owned prefix so the lifecycle's
# `agy update` refresh can replace it at runtime. Same channel and manifest
# the official install.sh uses; skipping install.sh keeps shell rc files
# under the lifecycle's control.
# =============================================================================
RUN set -eux; \
    agy_raw_arch="${TARGETARCH:-$(dpkg --print-architecture)}"; \
    case "${agy_raw_arch}" in \
        amd64) agy_arch=amd64 ;; \
        arm64) agy_arch=arm64 ;; \
        *) echo "Unsupported architecture: ${agy_raw_arch}" >&2; exit 1 ;; \
    esac; \
    manifest="$(curl -fsSL --retry 4 --connect-timeout 30 --max-time 60 "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/linux_${agy_arch}.json")"; \
    version="$(printf '%s' "${manifest}" | jq -er '.version | strings')"; \
    payload="$(printf '%s' "${manifest}" | jq -er '.url | strings')"; \
    checksum="$(printf '%s' "${manifest}" | jq -er '.sha512 | strings')"; \
    test -n "${version}" && test -n "${payload}" && test -n "${checksum}"; \
    case "${payload}" in https://*) ;; *) echo "Unexpected payload URL: ${payload}" >&2; exit 1 ;; esac; \
    curl -fsSL --retry 4 --connect-timeout 30 --max-time 180 -o /tmp/antigravity-cli.tar.gz "${payload}"; \
    printf '%s  /tmp/antigravity-cli.tar.gz\n' "${checksum}" | sha512sum -c -; \
    tar -xzf /tmp/antigravity-cli.tar.gz -C /tmp antigravity; \
    install -d -m 0755 -o vscode -g vscode /home/vscode/.local /home/vscode/.local/bin; \
    install -m 0755 -o vscode -g vscode /tmp/antigravity /home/vscode/.local/bin/agy; \
    rm -f /tmp/antigravity-cli.tar.gz /tmp/antigravity; \
    agy --version

# Install the current Node.js LTS and npm coding tools as the non-root user. The
# base image's shared NVM directory is group-writable by the vscode/nvm user.
COPY --chmod=0755 --chown=vscode:nvm install_npm_tools.py /usr/local/bin/dxaudio-install-npm-tools
USER vscode
RUN set -eux; \
    source "${NVM_DIR}/nvm.sh"; \
    umask 0002; \
    nvm install --lts; \
    nvm alias default 'lts/*'; \
    nvm cache clear
RUN DXAUDIO_NPM_CLEAN_CACHE=1 dxaudio-install-npm-tools
USER root

# Dev Containers may remap vscode's UID to match the host. npm stages existing
# package contents file-by-file during replacement, so every directory in the
# global package tree must remain writable through the stable nvm group.
RUN set -eux; \
    npm_prefix="$(npm prefix --global)"; \
    chgrp nvm "${npm_prefix}" "${npm_prefix}/bin" "${npm_prefix}/lib"; \
    chmod g+rws "${npm_prefix}" "${npm_prefix}/bin" "${npm_prefix}/lib"; \
    find "${npm_prefix}/lib/node_modules" -type d \
        -exec chgrp nvm {} + -exec chmod g+rws {} +; \
    nvm_group_id="$(getent group nvm | cut -d: -f3)"; \
    setpriv --reuid 12345 --regid 12345 --groups "${nvm_group_id}" test -w "${npm_prefix}/bin"; \
    test -z "$(setpriv --reuid 12345 --regid 12345 --groups "${nvm_group_id}" \
        find "${npm_prefix}/lib/node_modules" -type d ! -writable -print -quit)"

# Configure Git defaults (useful for devcontainer users).
RUN git config --system init.defaultBranch main \
    && git config --system core.autocrlf input \
    && git config --system core.eol lf

# Initialize zoxide for bash (add to bashrc for interactive shells).
RUN echo 'eval "$(zoxide init bash)"' >> /etc/bash.bashrc

# Add helpful aliases for installed CLI tools.
RUN { \
    echo ''; \
    echo '# DxAudio CLI aliases'; \
    echo 'if command -v fd >/dev/null 2>&1; then alias find="fd"; fi'; \
    echo 'if command -v bat >/dev/null 2>&1; then alias cat="bat --paging=never"; fi'; \
    echo 'if command -v rg >/dev/null 2>&1; then alias grep="rg"; fi'; \
    echo 'if command -v zoxide >/dev/null 2>&1; then alias cd="z"; alias cdi="zi"; fi'; \
    echo 'alias ll="ls -lah --color=auto"'; \
    echo 'alias lt="tree -a -I .git"'; \
    } >> /etc/bash.bashrc

# Enable VS Code terminal shell integration.
RUN echo '' >> /etc/bash.bashrc \
    && echo '# VS Code Shell Integration' >> /etc/bash.bashrc \
    && echo 'if [[ "$TERM_PROGRAM" == "vscode" ]]; then' >> /etc/bash.bashrc \
    && echo '  . "$(code --locate-shell-integration-path bash 2>/dev/null)" 2>/dev/null || true' >> /etc/bash.bashrc \
    && echo 'fi' >> /etc/bash.bashrc

# =============================================================================
# VERIFICATION
# =============================================================================
RUN echo "=== Environment Verification ===" \
    && echo "--- .NET SDKs ---" && dotnet --list-sdks \
    && test "$(dotnet --version)" = "10.0.404" \
    && echo "--- Node.js Tooling ---" && node --version && npm --version \
    && nanocoder --version && opencode --version && codex --version && claude --version && agy --version \
    && echo "--- PowerShell ---" && pwsh --version \
    && echo "--- MCP Server Runtimes ---" \
    && uvx --version \
    && echo "--- Core CLI Tools ---" \
    && bwrap --version && socat -V \
    && fd --version && bat --version && fzf --version && zoxide --version \
    && rg --version && jq --version && tree --version \
    && echo "=== Verification Complete ==="

# Pre-create the agent home directories that back Docker named volumes
# (devcontainer.json mounts). When the image lacks these paths, Docker
# initializes fresh volumes as root:root and every agent CLI fails to chmod
# them; a directory with correct ownership in the image is copied into the
# new volume, so mounts start writable.
RUN set -eux; \
    for dir in \
        /home/vscode/.codex \
        /home/vscode/.claude \
        /home/vscode/.claude-zai \
        /home/vscode/.claude-openrouter \
        /home/vscode/.local/share/opencode \
        /home/vscode/.config/nanocoder \
        /home/vscode/.gemini; \
    do mkdir -p "${dir}" && chown vscode:vscode "${dir}" && chmod 700 "${dir}"; done

USER vscode
