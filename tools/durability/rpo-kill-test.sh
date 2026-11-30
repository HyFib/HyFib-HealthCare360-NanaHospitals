#!/usr/bin/env bash
# Kill test: how many ACKNOWLEDGED commits survive the loss of the primary's disk, per protection strategy.
# A writer appends an id to its ack log only after PostgreSQL answered the INSERT's commit.
# Needs PostgreSQL 16 server binaries (BIN below). Run as the postgres user:  rpo-kill-test.sh <scenario> [stall-seconds]
#   archive   WAL archive to a second folder, archive_timeout 15 s (stands for HC360's 15 min)
#   async     asynchronous streaming standby (what Enable-HC360Replication.ps1 sets up)
#   sync      synchronous streaming standby (synchronous_standby_names, synchronous_commit = on)
#   vault     pg_receivewal --synchronous to a second folder, named in synchronous_standby_names (no second server)
# stall-seconds: freeze the receiving side that long just before the crash (a WiFi/LAN stall).
set -u
BIN=/usr/lib/postgresql/16/bin
SC=$1; STALL=${2:-0}
ROOT=${RPO_ROOT:-/var/lib/postgresql/rpo}/$SC-$STALL
P=5541; S=5542; R=5543
rm -rf "$ROOT"; mkdir -p "$ROOT"/{arch,ack,sock}; cd "$ROOT"
q() { "$BIN/psql" -h "$ROOT/sock" -p "$1" -d postgres -XAtq -c "$2"; }
conf() { cat >> "$1/postgresql.conf" <<EOF
port = $2
listen_addresses = ''
unix_socket_directories = '$ROOT/sock'
wal_level = replica
max_wal_senders = 10
fsync = on
logging_collector = off
EOF
}
"$BIN/initdb" -k -D pri -U postgres >/dev/null
conf pri $P
case $SC in
  archive) cat >> pri/postgresql.conf <<EOF
archive_mode = on
archive_command = 'cp %p $ROOT/arch/%f'
archive_timeout = 15s
EOF
  ;;
esac
"$BIN/pg_ctl" -D pri -l pri.log -w start >/dev/null
q $P "CREATE TABLE t(id bigint PRIMARY KEY, at timestamptz DEFAULT clock_timestamp())"

case $SC in
  archive) "$BIN/pg_basebackup" -h "$ROOT/sock" -p $P -D base -X stream -c fast ;;
  async|sync)
    "$BIN/pg_basebackup" -h "$ROOT/sock" -p $P -D sby -X stream -c fast -R
    conf sby $S; echo "primary_conninfo = 'host=$ROOT/sock port=$P application_name=standby1'" >> sby/postgresql.auto.conf
    "$BIN/pg_ctl" -D sby -l sby.log -w start >/dev/null
    if [ $SC = sync ]; then
      q $P "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (standby1)'"; q $P "ALTER SYSTEM SET synchronous_commit = 'on'"; q $P "SELECT pg_reload_conf()" >/dev/null
      until [ "$(q $P "SELECT sync_state FROM pg_stat_replication")" = sync ]; do sleep 0.2; done
    fi ;;
  vault)
    "$BIN/pg_basebackup" -h "$ROOT/sock" -p $P -D base -X stream -c fast
    q $P "SELECT pg_create_physical_replication_slot('vault')" >/dev/null
    "$BIN/pg_receivewal" -d "host=$ROOT/sock port=$P application_name=vault" -S vault -D arch --synchronous 2> recv.log &
    RECV=$!
    q $P "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (vault)'"; q $P "ALTER SYSTEM SET synchronous_commit = 'on'"; q $P "SELECT pg_reload_conf()" >/dev/null
    until [ "$(q $P "SELECT sync_state FROM pg_stat_replication WHERE application_name='vault'")" = sync ]; do sleep 0.2; done ;;
esac

# Four writers; each commit is one INSERT, and its id is logged only after the server acknowledged it.
for w in 1 2 3 4; do
  ( i=0; while :; do i=$((i+1)); n=$((w*100000000+i)); printf 'INSERT INTO t(id) VALUES (%d);\n\\echo %d\n' $n $n; done ) \
    | "$BIN/psql" -h "$ROOT/sock" -p $P -d postgres -XAtq -v ON_ERROR_STOP=1 > ack/$w.log 2>/dev/null &
done
sleep $((20 + RANDOM % 6))

if [ "$STALL" -gt 0 ]; then
  case $SC in
    async|sync) WR=$(pgrep -f "walreceiver" | head -1); kill -STOP "$WR" ;;
    vault) kill -STOP $RECV ;;
  esac
  sleep "$STALL"
fi
ACKED_BEFORE=$(cat ack/*.log | wc -l)
# The primary's disk dies: no shutdown, no last flush to anywhere, the data directory is gone.
PM=$(head -1 pri/postmaster.pid); kill -9 $PM $(pgrep -P $PM); rm -rf pri
wait 2>/dev/null &
sleep 1
ACKED=$(cat ack/*.log | wc -l)

case $SC in
  async|sync)
    [ "$STALL" -gt 0 ] && kill -CONT "$WR" 2>/dev/null
    sleep 2; "$BIN/pg_ctl" -D sby -w promote >/dev/null; NEW=$S ;;
  archive|vault)
    if [ $SC = vault ]; then
      kill -CONT $RECV 2>/dev/null; sleep 1; kill $RECV 2>/dev/null; sleep 1
      # The segment being received when the primary died is <name>.partial: recovery reads it under its own name.
      for f in arch/*.partial; do [ -e "$f" ] && cp "$f" "${f%.partial}"; done
    fi
    conf base $R
    echo "restore_command = 'cp $ROOT/arch/%f %p'" >> base/postgresql.conf
    touch base/recovery.signal; chmod 700 base
    "$BIN/pg_ctl" -D base -l base.log -w start >/dev/null
    until [ "$(q $R "SELECT pg_is_in_recovery()")" = f ]; do sleep 0.5; done; NEW=$R ;;
esac

cat ack/*.log > acked.txt
q $NEW "CREATE TABLE acked(id bigint)"; "$BIN/psql" -h "$ROOT/sock" -p $NEW -d postgres -XAtq -c "\\copy acked FROM '$ROOT/acked.txt'"
LOST=$(q $NEW "SELECT count(*) FROM acked a WHERE NOT EXISTS (SELECT 1 FROM t WHERE t.id = a.id)")
SURV=$(q $NEW "SELECT count(*) FROM t")
printf 'RESULT scenario=%s stall=%ss acknowledged=%s acknowledged_during_stall=%s survived_rows=%s LOST_ACKNOWLEDGED=%s\n' \
  "$SC" "$STALL" "$ACKED" "$((ACKED-ACKED_BEFORE))" "$SURV" "$LOST"
"$BIN/pg_ctl" -D "$( [ $NEW = $S ] && echo sby || echo base )" -m immediate stop >/dev/null 2>&1
pkill -9 -f "$ROOT" 2>/dev/null
exit 0
