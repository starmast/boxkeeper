#!/usr/bin/env bash
# Runs the panel's tests in Linux, in a container, along with real SFTP and FTP servers. Needs Docker.
# The project folder is only read. Extra arguments go to "dotnet test", such as: --filter ControlTests
#
# With "--database postgres", "mysql" or "mariadb" in front of them, the panels in the tests keep their data in the oldest version of that which
# Boxkeeper supports. BOXKEEPER_TEST_IMAGE chooses another one, such as postgres:19-alpine.
set -euo pipefail
cd "$(dirname "$0")/.."
here=$(pwd -W 2>/dev/null || pwd) # Docker on Windows wants C:/..., not /c/...
export MSYS_NO_PATHCONV=1

more=()
if [ "${1:-}" = --database ]; then
	kind=${2:-}
	shift 2 || true
	name=boxkeeper-test-database-$$

	# Nothing in it is kept, so it can stay in memory. Each test makes a database of its own, and many of them run at once.
	case "$kind" in
		postgres)
			image=postgres:14-alpine
			address=postgres://postgres:test@127.0.0.1/postgres
			options=(-e POSTGRES_PASSWORD=test -e POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256 -e PGDATA=/data --tmpfs /data) # It would take any password from 127.0.0.1.
			arguments=(-c max_connections=600 -c fsync=off)
			ask=(pg_isready -h 127.0.0.1) ;;
		mysql)
			image=mysql:8.0
			address=mysql://root:test@127.0.0.1/mysql
			options=(-e MYSQL_ROOT_PASSWORD=test --tmpfs /var/lib/mysql)
			arguments=(--max-connections=600 --skip-log-bin)
			ask=(mysqladmin -h127.0.0.1 -uroot -ptest status) ;;
		mariadb)
			image=mariadb:10.6
			address=mariadb://root:test@127.0.0.1/mysql
			options=(-e MARIADB_ROOT_PASSWORD=test --tmpfs /var/lib/mysql)
			arguments=(--max-connections=600)
			ask=(mariadb-admin -h127.0.0.1 -uroot -ptest status) ;;
		*) echo "Choose postgres, mysql or mariadb after --database." >&2; exit 1 ;;
	esac
	trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT
	docker run -d --name "$name" "${options[@]}" "${BOXKEEPER_TEST_IMAGE:-$image}" "${arguments[@]}" >/dev/null
	for ((i = 0; ; i++)); do
		docker exec "$name" "${ask[@]}" >/dev/null 2>&1 && break
		if ((i == 90)); then docker logs --tail 30 "$name" >&2; echo "The database didn't start." >&2; exit 1; fi
		sleep 1
	done

	# Both containers share one network, so it is at 127.0.0.1 for the tests.
	more=(--network "container:$name" -e "BOXKEEPER_TEST_DATABASE=$address" -e "BOXKEEPER_TEST_DELAY=${BOXKEEPER_TEST_DELAY:-0}")
fi

docker build --quiet --tag boxkeeper-test tools/test-linux
docker run --rm \
	-v "$here:/project:ro" \
	-v boxkeeper-nuget:/root/.nuget/packages \
	-e TMPDIR=/home/renter -e BOXKEEPER_FILE_SERVERS=127.0.0.1 \
	${more[@]+"${more[@]}"} \
	boxkeeper-test \
	bash -c '
		file-servers
		mkdir /work && cd /project
		tar -c --exclude=bin --exclude=obj --exclude=node_modules VERSION packaging panel protocol addon languages | tar -x -C /work
		cd /work/panel && exec dotnet test Boxkeeper.slnx --nologo "$@"
	' bash "$@"
