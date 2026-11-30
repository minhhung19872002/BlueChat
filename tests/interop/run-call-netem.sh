#!/bin/sh
# Runs the group call (PEOPLE, default 9) on the media node under each bad-network profile of spec §12 and prints the
# measured freeze and concealment shares. netem is applied on both containers' eth0 (through their netshoot sidecars), so
# both directions suffer.
#   PROFILES="clean loss5 loss10 loss20 delay150 delay300 rate500" PEOPLE=9 sh tests/interop/run-call-netem.sh
set -eu
export MSYS_NO_PATHCONV=1
compose="docker compose -f tests/interop/call-netem.yml"
PEOPLE=${PEOPLE:-9}
TILES=${TILES:-4}
WIDTH=${W:-320}
DURATION=${DURATION:-30000}
PROFILES=${PROFILES:-"clean loss5 loss10 loss20 delay150 delay300 rate500"}

netem() {
  case "$1" in
    clean) echo "" ;;
    loss5) echo "loss 5%" ;;
    loss10) echo "loss 10%" ;;
    loss20) echo "loss 20%" ;;
    delay150) echo "delay 75ms 10ms" ;;   # 75 ms each way: 150 ms round trip added
    delay300) echo "delay 150ms 20ms" ;;
    rate500) echo "rate 500kbit" ;;
    rate2000) echo "rate 2000kbit" ;;   # a group call (PEOPLE=3) whose downlinks cannot carry every tile at full size
    down1000) echo "rate 1000kbit" ;;   # with NETEM_ON=lab: only what the node sends is limited (downstream BWE)
    down1500) echo "rate 1500kbit" ;;   # with NETEM_ON=lab, PEOPLE=3: room for audio and one small tile each
    down600) echo "rate 600kbit" ;;     # with NETEM_ON=lab, PEOPLE=2: one person's own slow downlink (the real case)
    *) echo "unknown profile $1" >&2; exit 2 ;;
  esac
}

# Thresholds approved by the owner (docs/00 D35): "video-frozen-share audio-concealed-share" over the steady window.
limits() {
  case "$1" in
    clean) echo "0.02 0.02" ;;
    loss5) echo "0.05 0.03" ;;
    loss10) echo "0.10 0.05" ;;
    loss20) echo "0.25 0.10" ;;
    delay150|delay300) echo "0.04 0.04" ;;
    rate500) echo "1 0.03" ;;   # video may be degraded at 500 kbps; speech must stay clear
    rate2000) echo "1 0.03" ;;  # video is lowered by the allocation rather than frozen; speech must stay clear
    down1000) echo "1 0.03" ;;   # 3 × (browser audio + smallest layer) does not fit: speech must stay clear
    down1500) echo "0.10 0.03" ;;
    down600) echo "0.05 0.02" ;;
  esac
}

for c in lab browsers; do
  until $compose exec -T $c-net sh -c "command -v tc" >/dev/null 2>&1; do sleep 2; done
done
until $compose exec -T browsers sh -c "node -e \"fetch('http://localhost:5298/health/live').then(r=>process.exit(r.ok?0:1),()=>process.exit(1))\"" 2>/dev/null; do sleep 3; done

status=0
for p in $PROFILES; do
  rule=$(netem "$p")
  for c in lab browsers; do
    $compose exec -T $c-net tc qdisc del dev eth0 root 2>/dev/null || true
  done
  # NETEM_ON (default both): "lab" limits only what the node sends, "browsers" only what the browsers send.
  for c in ${NETEM_ON:-lab browsers}; do
    [ -n "$rule" ] && $compose exec -T $c-net sh -c "tc qdisc add dev eth0 root netem $rule"
  done
  set -- $(limits "$p")
  freeze=${MAX_FREEZE:-$1}
  conceal=${MAX_CONCEAL:-$2}
  echo "== $p ($rule) limits: frozen <= $freeze, concealed <= $conceal"
  $compose exec -T -e CALL_URL=http://localhost:5298/ -e BROWSERS=chromium -e PEOPLE="$PEOPLE" -e TILES="$TILES" -e W="$WIDTH" \
    -e DURATION="$DURATION" -e MIN_FRAMES="${MIN_FRAMES:-30}" -e MIN_AUDIO="${MIN_AUDIO:-150}" -e OUT="-$p" \
    -e MAX_FREEZE="$freeze" -e MAX_CONCEAL="$conceal" -e WARMUP="${WARMUP:-5000}" \
    -e SIMULCAST="${SIMULCAST:-0}" -e LAYER="${LAYER:-}" \
    -e EXPECT_LOSS="$(case $p in loss*) echo 1 ;; *) echo 0 ;; esac)" browsers node call-browsers.mjs || status=1
done
for c in lab browsers; do $compose exec -T $c-net tc qdisc del dev eth0 root 2>/dev/null || true; done
mkdir -p tests/phase0/out
$compose cp browsers:/w/out/. tests/phase0/out/ >/dev/null 2>&1 || true
exit $status
