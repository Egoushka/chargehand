# The image a driven writing session runs in (ADR 0039): the .NET 10 and 11 SDKs, Node, Python, git, Claude Code and Codex at the profile's pinned versions, the
# chargehand plugin and the `chargehand session` driver. No Docker client, no cloud CLI, no credential. Build from the repository root:
#   docker build -f images/session/Dockerfile -t chargehand-session .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Chargehand.Cli -c Release -o /out

FROM mcr.microsoft.com/dotnet/sdk:10.0
# The SDK this repository's global.json pins, beside the base's 10.0, whose runtime the net10.0 tests need. A session without it edits or deletes global.json to make `dotnet` run (#1343).
COPY --from=build /usr/share/dotnet /usr/share/dotnet
COPY global.json /tmp/sdk-pin/
RUN cd /tmp/sdk-pin && dotnet --version && dotnet --list-runtimes | grep -q '^Microsoft.NETCore.App 10\.' && rm -r /tmp/sdk-pin
# claude_code.version in the profile must be satisfied by this: an exact string, or `>=X.Y.Z` to take X.Y.Z and
# newer of major X without a matching profile change — prefer `>=` where this argument moves on its own schedule
# (the adapter refuses to run otherwise, ADR 0020).
ARG CLAUDE_CODE_VERSION=2.1.283
# codex.version in the profile must be this exact string when driven.agent is codex (ADR 0109). The session's CODEX_HOME is a mount the runner adds.
ARG CODEX_VERSION=0.174.0
# Node from nodejs.org, checked against its SHASUMS256.txt: the distribution's nodejs (18) cannot run repositories that need 26 (type stripping).
ARG NODE_VERSION=26.10.0
ARG NODE_SHA256_X64=ca70e9e349de048b9522abb3adc05b3bd6f43c5ffd3ec57916c7da292f59f022
ARG NODE_SHA256_ARM64=7a6353f63eb3d04765004b4adf172616243e4522434635cb1d26288658b04ab5
ARG TARGETARCH
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl git python3 python3-pip python3-venv xz-utils \
    && case "${TARGETARCH:-$(dpkg --print-architecture)}" in \
         amd64) arch=x64 sha="$NODE_SHA256_X64" ;; \
         arm64) arch=arm64 sha="$NODE_SHA256_ARM64" ;; \
         *) echo "no Node build for this architecture" >&2; exit 1 ;; \
       esac \
    && curl -fsSLo /tmp/node.tar.xz "https://nodejs.org/dist/v${NODE_VERSION}/node-v${NODE_VERSION}-linux-${arch}.tar.xz" \
    && echo "${sha}  /tmp/node.tar.xz" | sha256sum -c - \
    && tar -xJf /tmp/node.tar.xz -C /usr/local --strip-components=1 --no-same-owner \
    && rm /tmp/node.tar.xz \
    && npm install -g "@anthropic-ai/claude-code@${CLAUDE_CODE_VERSION}" "@openai/codex@${CODEX_VERSION}" \
    && codex --version \
    && npm cache clean --force \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --uid 10001 --create-home --home-dir /home/session --shell /bin/bash session
# agent-checks, pinned to a tag, installed here so the no-network verification run has it (ADR 0039). pipx puts the venv under /opt and the entry point on PATH.
ARG AGENT_CHECKS_VERSION=v0.1.6
RUN apt-get update \
    && apt-get install -y --no-install-recommends pipx \
    && PIPX_HOME=/opt/pipx PIPX_BIN_DIR=/usr/local/bin pipx install "git+https://github.com/Egoushka/agent-checks@${AGENT_CHECKS_VERSION}" \
    && agent-checks --version \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /out /opt/chargehand
COPY plugins/chargehand /opt/chargehand-plugin
# A new named volume mounted here takes this ownership on first use, so the non-root session can write it. /cache/<ecosystem> are where the shared package caches of ADR 0048 mount (driven.services.caches).
RUN mkdir -p /work /out /cache/nuget /cache/npm /cache/pip /cache/gradle /cache/maven && chown 10001:10001 /work /out /cache/nuget /cache/npm /cache/pip /cache/gradle /cache/maven
# The tools this image has, from their own --version output, so a session reads them from its environment note instead of probing (ADR 0048). An image variant built FROM this one runs it again.
RUN dotnet /opt/chargehand/Chargehand.Cli.dll session --probe /opt/chargehand/environment.json
# The runner starts the container with a read-only root and a tmpfs at /home/session and /tmp: Claude Code's own state goes there. The .NET CLI home and the NuGet package cache sit under /work instead, on the volume: a restore of a real solution does not fit the tmpfs.
ENV HOME=/home/session DISABLE_AUTOUPDATER=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_HOME=/work/.dotnet NUGET_PACKAGES=/work/.nuget/packages CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1
USER 10001
WORKDIR /work
# The runner passes the verb: `session` for a session, `verify-branch` for the fresh verification run.
ENTRYPOINT ["dotnet", "/opt/chargehand/Chargehand.Cli.dll"]
CMD ["session"]
