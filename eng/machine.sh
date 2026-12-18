#!/usr/bin/env bash
# The machine's processor as uname names it (x86_64, aarch64, arm64), sourced by the scripts that download a build for
# this machine. On Windows on Arm, Git Bash can run as x64 under emulation and uname says x86_64 there: Windows' own
# PROCESSOR_IDENTIFIER names the real processor ("ARMv8 (64-bit) Family 8 …"), and the machine is aarch64 (the Windows
# on Arm runner fetched Node.js and Godot for x64, PR #717's run 48624992218).
machine_arch() {
  case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*)
      case "${PROCESSOR_ARCHITEW6432:-${PROCESSOR_ARCHITECTURE:-}} ${PROCESSOR_IDENTIFIER:-}" in
        ARM64* | *ARMv8* | *ARM64*) echo aarch64; return ;;
      esac ;;
  esac
  uname -m
}
