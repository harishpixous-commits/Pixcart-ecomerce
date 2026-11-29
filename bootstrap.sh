#!/bin/bash
# Rebuild the .NET test box after a sandbox wipe. Needs ~/.vault/github-push-pixcart-ecomerce-*/ (tools vault write-file username + password) first.
cat > /tmp/askpass.sh <<'EOT'
#!/bin/bash
d=$(ls -d ~/.vault/github-push-pixcart-ecomerce-*/ | head -1)
case "$1" in Username*) cat $d/username;; *) cat $d/password;; esac
EOT
chmod +x /tmp/askpass.sh
export GIT_ASKPASS=/tmp/askpass.sh GIT_TERMINAL_PROMPT=0
REPO=https://github.com/harishpixous-commits/Pixcart-ecomerce.git
[ -d /tmp/pixcart-continue ] || git clone -q -b instinct/continue $REPO /tmp/pixcart-continue
cd /tmp
[ -x ~/dotnet/dotnet ] || { curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh; bash dotnet-install.sh --channel 10.0 --install-dir $HOME/dotnet > dotnet_inst.log 2>&1; }
if [ ! -x ~/mysql/bin/mysqld ]; then curl -sSL -o /tmp/mysql.tar.xz https://dev.mysql.com/get/Downloads/MySQL-8.4/mysql-8.4.9-linux-glibc2.28-x86_64.tar.xz && mkdir -p ~/mysql && tar -xJf /tmp/mysql.tar.xz -C ~/mysql --strip-components=1; fi
if [ ! -e ~/lib/usr/lib/x86_64-linux-gnu/libaio.so.1 ]; then mkdir -p ~/lib /tmp/deb && cd /tmp/deb && apt-get download libaio1 && for f in *.deb; do dpkg -x $f ~/lib; done; cd /tmp; fi
export LD_LIBRARY_PATH=$HOME/lib/usr/lib/x86_64-linux-gnu PATH=$HOME/dotnet:$PATH DOTNET_ROOT=$HOME/dotnet
[ -d ~/mydata/mysql ] || ~/mysql/bin/mysqld --no-defaults --initialize-insecure --datadir=$HOME/mydata --basedir=$HOME/mysql > /tmp/myinit2.log 2>&1
cd /tmp/pixcart-continue/PixCartAPI && dotnet build 2>&1 | grep -E "Error\(s\)"
echo BOOTSTRAPPED
