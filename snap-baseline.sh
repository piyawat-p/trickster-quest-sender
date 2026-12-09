#!/bin/bash
# Snap the starting pictures ("ภาพตั้งต้น") of a quest dialog yourself, page by page:
#   F9 = snap the page on screen · F8 = undo last · F10 = done (or Ctrl+C)
#
#   ./snap-baseline.sh                 # Rookie G
#   ./snap-baseline.sh "Part-Timer G"
#
# Output: windows/TricksterQuestSender.Core/Baselines/<name>.json (embedded into the Windows app)
#         baseline-snaps/<name>-<time>/NN-full.png, NN-page.png (to check by eye; not committed)
set -euo pipefail
cd "$(dirname "$0")"

NAME="${1:-Rookie G}"
bash build-app.sh > /dev/null
exec build/TricksterQuestSender.app/Contents/MacOS/TricksterQuestSender \
    --snap-baseline "$NAME" \
    --out windows/TricksterQuestSender.Core/Baselines \
    --pictures baseline-snaps
