#!/bin/bash
# one test class per chunk; each result is committed and pushed to instinct/test-results (by URL), so a wipe never loses counts. Skips classes that already have a result file.
REPO=https://github.com/harishpixous-commits/Pixcart-ecomerce.git
export GIT_ASKPASS=/tmp/askpass.sh GIT_TERMINAL_PROMPT=0 LD_LIBRARY_PATH=$HOME/lib/usr/lib/x86_64-linux-gnu PATH=$HOME/dotnet:$PATH DOTNET_ROOT=$HOME/dotnet
cd ~/results
git fetch -q $REPO instinct/test-results 2>/dev/null && git reset -q --hard FETCH_HEAD
cd /tmp/pixcart-continue/PixCartAPI
git -C /tmp/pixcart-continue rev-parse HEAD > ~/results/SHA.txt
grep -h -o -E "public (sealed )?class [A-Za-z0-9_]+" Tests/*.cs | awk '{print $NF}' | sort -u > /tmp/classes.txt
for cls in $(cat /tmp/classes.txt); do
  [ -s ~/results/r/$cls.txt ] && continue
  pkill -x mysqld; sleep 2
  $HOME/mysql/bin/mysqld --no-defaults --datadir=$HOME/mydata --basedir=$HOME/mysql --port=3307 --socket=/tmp/my.sock --mysqlx=OFF --innodb-buffer-pool-size=128M --skip-log-bin >/tmp/mysqld.log 2>&1 &
  for i in $(seq 40); do $HOME/mysql/bin/mysqladmin --no-defaults -uroot --socket=/tmp/my.sock ping >/dev/null 2>&1 && break; $HOME/mysql/bin/mysqladmin --no-defaults -uroot -ppixcart --socket=/tmp/my.sock ping >/dev/null 2>&1 && break; sleep 1; done
  $HOME/mysql/bin/mysql --no-defaults -uroot --socket=/tmp/my.sock -e "ALTER USER 'root'@'localhost' IDENTIFIED BY 'pixcart'" 2>/dev/null
  timeout 1500 dotnet test --no-build --filter "FullyQualifiedName~.$cls" 2>&1 | grep -E "^(Passed!|Failed!)|^\s+Failed |No test matches" > /tmp/r.tmp
  $HOME/mysql/bin/mysqladmin --no-defaults -uroot -ppixcart --socket=/tmp/my.sock shutdown >/dev/null 2>&1
  mkdir -p ~/results/r; [ -s /tmp/r.tmp ] || echo "NO RESULT" > /tmp/r.tmp
  cp /tmp/r.tmp ~/results/r/$cls.txt
  (cd ~/results && git add -A && git commit -q -m "result $cls" && git push -q $REPO HEAD:instinct/test-results 2>&1 | tail -1)
done
echo ALLDONE > ~/results/DONE.txt; (cd ~/results && git add -A && git commit -q -m done && git push -q $REPO HEAD:instinct/test-results)
