#!/usr/bin/env bash
# Runs the panel's tests in Linux, in a container, along with real SFTP and FTP servers. Needs Docker.
# The project folder is only read. Extra arguments go to "dotnet test", such as: --filter ControlTests
set -euo pipefail
cd "$(dirname "$0")/.."
here=$(pwd -W 2>/dev/null || pwd) # Docker on Windows wants C:/..., not /c/...

docker build --quiet --tag boxkeeper-test tools/test-linux
MSYS_NO_PATHCONV=1 docker run --rm \
	-v "$here:/project:ro" \
	-v boxkeeper-nuget:/root/.nuget/packages \
	-e TMPDIR=/home/renter -e BOXKEEPER_FILE_SERVERS=127.0.0.1 \
	boxkeeper-test \
	bash -c '
		file-servers
		mkdir /work && cd /project
		tar -c --exclude=bin --exclude=obj --exclude=node_modules VERSION packaging panel protocol addon languages | tar -x -C /work
		cd /work/panel && exec dotnet test Boxkeeper.slnx --nologo "$@"
	' bash "$@"
