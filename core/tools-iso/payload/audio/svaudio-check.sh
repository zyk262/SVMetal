#!/bin/bash
# SVMetal v0.7.9.1-hotfix.2 — macOS CoreAudio & Stereo L/R Audition Diagnostic (Zero Xcode CLT)
set -u
OUT="${HOME}/Desktop/svaudio-diag.txt"
PLAY_TEST=0
if [[ "${1:-}" == "--play-test" ]]; then
  PLAY_TEST=1
fi

{
  echo "=== SVMetal v0.7.9.1-hotfix.2 macOS CoreAudio / CoreMIDI Diagnostic ==="
  date
  sw_vers 2>/dev/null || true
  echo ""
  echo "--- 1. CoreAudio Devices (system_profiler SPAudioDataType) ---"
  system_profiler SPAudioDataType 2>/dev/null || true
  echo ""
  echo "--- 2. Audio HAL & VirtIO Sound Kext/DriverKit Check ---"
  ioreg -l 2>/dev/null | grep -iE 'VirtIOSound|AppleUSBAudio|AppleHDA|IOAudioDevice' | head -n 30 || true
  echo ""
  echo "--- 3. Output Volume & Mute Status (osascript) ---"
  osascript -e 'get volume settings' 2>/dev/null || true
  echo ""
  echo "--- 4. USB Audio / MIDI Devices (system_profiler SPUSBDataType) ---"
  system_profiler SPUSBDataType 2>/dev/null | grep -E 'Product ID|Vendor ID|Manufacturer|Audio|MIDI|FTDI|Serial|SVCLIP' -B 1 -A 1 || true
  echo ""
  if [[ "${PLAY_TEST}" -eq 1 ]]; then
    echo "--- 5. Real Audio Playback & L/R Stereo Channel Audition ---"
    if command -v afplay >/dev/null 2>&1; then
      if [[ -f /System/Library/Sounds/Glass.aiff ]]; then
        echo "[Play 1/3] System sound: /System/Library/Sounds/Glass.aiff"
        afplay /System/Library/Sounds/Glass.aiff || echo "afplay Glass.aiff failed"
      fi
      TMPDIR_AUD="$(mktemp -d)"
      /usr/bin/perl -e '
        use strict; use warnings;
        sub make_lr_wav {
          my ($path, $sr) = @_;
          my $n = int($sr * 3.0);
          my $data = "";
          my $pi2 = 6.283185307179586;
          for (my $i = 0; $i < $n; $i++) {
            my $t = $i / $sr;
            my ($l, $r) = (0, 0);
            if ($t < 1.0) {
              $l = int(11000 * sin($pi2 * 440.0 * $t));
            } elsif ($t < 2.0) {
              $r = int(11000 * sin($pi2 * 660.0 * $t));
            } else {
              $l = int(9000 * sin($pi2 * 523.25 * $t));
              $r = int(9000 * sin($pi2 * 659.25 * $t));
            }
            $data .= pack("s<s<", $l, $r);
          }
          my $dlen = length($data);
          my $hdr = pack("a4Va4a4VvvVVvv",
            "RIFF", 36 + $dlen, "WAVE",
            "fmt ", 16, 1, 2, $sr, $sr * 4, 4, 16) . pack("a4V", "data", $dlen);
          open my $fh, ">:raw", $path or die $!;
          print $fh $hdr, $data;
          close $fh;
        }
        make_lr_wav("$ARGV[0]/lr-48k.wav", 48000);
        make_lr_wav("$ARGV[0]/lr-44k.wav", 44100);
      ' "${TMPDIR_AUD}"
      echo "[Play 2/3] 48 kHz Stereo L(440Hz) -> R(660Hz) -> Both (3s)"
      afplay "${TMPDIR_AUD}/lr-48k.wav" || echo "afplay lr-48k.wav failed"
      echo "[Play 3/3] 44.1 kHz Stereo L(440Hz) -> R(660Hz) -> Both (3s)"
      afplay "${TMPDIR_AUD}/lr-44k.wav" || echo "afplay lr-44k.wav failed"
      rm -rf "${TMPDIR_AUD}"
    else
      echo "afplay not found"
    fi
  else
    echo "--- 5. Quick Playback Hint ---"
    echo "Run with --play-test to audition system Glass.aiff + 48kHz/44.1kHz Left/Right stereo test tones:"
    echo "  bash /Volumes/SVMETAL_TOOLS/audio/svaudio-check.sh --play-test"
  fi
  echo ""
  echo "=== Saved to ${OUT} ==="
} | tee "${OUT}"
