#!/usr/bin/env bash
# Starts the file servers for the tests, each with another habit seen at game hosts.
set -euo pipefail

# SFTP with a password, starting in the customer's folder.
/usr/sbin/sshd -p 2222 -o PermitRootLogin=yes -o PasswordAuthentication=yes

# SFTP that asks for the password as a question, and shows nothing outside the customer's folder.
/usr/sbin/sshd -p 2223 -o PermitRootLogin=yes -o PasswordAuthentication=no -o KbdInteractiveAuthentication=yes -o UsePAM=yes \
	-o ChrootDirectory=/home/renter -o ForceCommand=internal-sftp

ftp() { # port, then more settings
	printf '%s\n' listen=YES listen_port="$1" anonymous_enable=NO local_enable=YES write_enable=YES local_umask=022 chroot_local_user=YES \
		allow_writeable_chroot=YES pasv_min_port=30000 pasv_max_port=30999 secure_chroot_dir=/run/vsftpd/empty seccomp_sandbox=NO \
		pam_service_name=login background=NO setproctitle_enable=YES "${@:2}" > "/etc/vsftpd.$1.conf"
	vsftpd "/etc/vsftpd.$1.conf" &
}
tls=(ssl_enable=YES rsa_cert_file=/etc/ftp.crt rsa_private_key_file=/etc/ftp.pem force_local_logins_ssl=YES force_local_data_ssl=YES)
ftp 2121 "${tls[@]}" require_ssl_reuse=NO
ftp 2122 "${tls[@]}" require_ssl_reuse=YES
ftp 2123
