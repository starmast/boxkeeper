# Everything that the panel's tests need in Linux: .NET, and file servers like the ones at game hosts.
FROM mcr.microsoft.com/dotnet/sdk:10.0
RUN apt-get update && apt-get install -y --no-install-recommends openssh-server vsftpd openssl procps && rm -rf /var/lib/apt/lists/*

# A customer. It is root under another name, so that the tests and the file servers can use each other's files.
RUN useradd --non-unique --uid 0 --gid 0 --create-home --shell /bin/bash renter && echo 'renter:only for tests' | chpasswd \
	&& mkdir -p /run/sshd /run/vsftpd/empty \
	&& openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -subj /CN=ftp.test -keyout /etc/ftp.pem -out /etc/ftp.crt
COPY --chmod=755 file-servers.sh /usr/local/bin/file-servers
