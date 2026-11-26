#!/usr/bin/env bash
# Optimer's tripwire for Windows (intent "Repository"; CLAUDE.md Windows rules).
# Fails when windows/src names a forbidden API anywhere, or a module-bound API outside its allowed file/folder.
# Usage: scripts/windows-choke-points.sh [source-dir]   (default: windows/src; paths below are relative to it)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="${1:-$ROOT/windows/src}"
[ -d "$SRC" ] || { echo "FAIL: no source folder $SRC"; exit 1; }
INCLUDES=(--include='*.[cC][sS]' --include='*.[xX][aA][mM][lL]')

FORBIDDEN=(
  # deleting outside Cleaner.cs (File.Delete and Directory.Delete are banned everywhere; Cleaner uses DeleteFileW/RemoveDirectoryW)
  '\b(File|Directory|FileSystem)\.Delete[A-Za-z]*\b'
  '\.Delete\s*\('
  '\bSHFileOperation[A-Za-z]*\b|\bSHEmptyRecycleBin[A-Za-z]*\b|\bFOFX_RECYCLEONDELETE\b'
  '\bFileDispositionInfo[A-Za-z]*\b|\bFILE_DISPOSITION_[A-Z_]+\b|\bDeleteOnClose\b|\bFILE_FLAG_DELETE_ON_CLOSE\b'
  '\bFile\.Replace\b|\bReplaceFile[A-Za-z]*\b|\bMoveTo\s*\('
  # WinRT storage and shell scripting objects
  '\b(Delete|Move|Rename|MoveAndReplace|Copy|CopyAndReplace)Async\b|\bStorageDeleteOption\b'
  'Shell\.Application|\bInvokeVerb[A-Za-z]*\b|\bMoveHere\b|\bCopyHere\b|\bShell32\.(Shell|Folder)[A-Za-z]*\b'
  '\bSetFileInformationByHandle\b|\b(Nt|Zw)SetInformationFile\b|\bFileRenameInfo[A-Za-z]*\b'
  # process killing / forced termination (graceful WM_CLOSE in AppQuitter.cs only)
  '\.Kill\s*\(|\bTerminateProcess\b|\bEndTask\b|\bWM_QUIT\b|\bCreateProcess[A-Za-z]*\b|\bShellExecute[A-Za-z]*\b|\bWinExec\b'
  '"[Rr][Uu][Nn][Aa][Ss]"|\bRm(Shutdown|Restart)\b'
  # shortcuts & cloud placeholders: never mutated or hydrated
  '\bSLR_UPDATE\b|\.Save\s*\([^,()]*,'
  '\bCf(HydratePlaceholder|DehydratePlaceholder|SetPinState|SetInSyncState|ConvertToPlaceholder|UpdatePlaceholder|RevertPlaceholder)\b'
  '\bNavigateUri\b'
  # names hidden behind using static or an alias
  '\busing\s+static\s+(System\.IO\.(File|Directory|FileInfo|DirectoryInfo|FileSystemInfo)|System\.Diagnostics\.Process|Microsoft\.VisualBasic|Windows\.System\.Launcher|Windows\.Storage)\b'
  '\busing\s+[A-Za-z_][A-Za-z0-9_]*\s*=\s*(global::)?(System\.IO\.(File|Directory|FileInfo|DirectoryInfo|FileSystemInfo)|System\.Diagnostics\.Process|Microsoft\.VisualBasic|Windows\.System\.Launcher|Windows\.Storage)\b'
)

BOUND=(
  # FileInfo/DirectoryInfo carry Delete, MoveTo, Replace and CopyTo, so they are banned except in the one file that only reads sizes
  # (owner decision 2026-11-25: DiskMeasurer.cs enumerates a folder tree for the non-blocking Measure; every writing member
  # stays banned there too, by FILE_BANS below)
  'Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|\b(FileInfo|DirectoryInfo|FileSystemInfo)\b'
  'Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs|\bIFileOperation[A-Za-z]*\b|\bCLSID_FileOperation\b|\bFOF_[A-Z_]+\b|3[aA][dD]05575|947[aA][aA][bB]5[fF]|\bIFileOperationProgressSink\b'
  'Ambysto.Optimer.Core/Cleanup/Cleaner.cs|\bDeleteFile[A-Za-z]*\b|\bRemoveDirectory[A-Za-z]*\b|\.MoveToRecycleBinAndVerify\s*\('
  'Ambysto.Optimer.Core/Monitor/AppQuitter.cs|\bPostMessage[A-Za-z]*\b|\bWM_CLOSE\b'
  'Ambysto.Optimer.Core/Cleanup/|\bSafetyGate\b|\bInUseChecker\b'
  'Ambysto.Optimer.Core/Cleanup/CleanupStore.cs|\.Approve\s*\('
  'Ambysto.Optimer.Core/Licensing/LoginItem.cs|\.(SetValue|CreateSubKey|DeleteValue|DeleteSubKey[A-Za-z]*|SetAccessControl)\s*\(|OpenSubKey\([^)]*(writable:\s*true|,\s*true\s*\))|\bRegistry\.SetValue\b|\bReg(Set|Create|Delete|Save|Restore|Replace|Load|Unload|Rename|Copy)[A-Za-z]*\b|\bRegistryKeyPermissionCheck\.ReadWrite'
  'Ambysto.Optimer.App/SystemLauncher.cs|\bLauncher\b|\bLaunch(Uri|Folder|File)[A-Za-z]*\b|\bProcess\.Start\b|\bProcessStartInfo\b|\.StartInfo\b|\bnew\s+Process\s*[({]'
)

# Inside the one place where FileInfo/DirectoryInfo are allowed (the BOUND entry above), no member that writes may appear at all: the
# names are banned as words (so "x. Replace(", "./**/CopyTo(", a method group, or a call split over lines cannot slip past a "\.name("
# pattern), and so are the attribute and timestamp members, in any form (an assignment can be split, parenthesised or a tuple), except
# the one whole-line read in FILE_BAN_EXEMPT (matched on the line without the source-dir prefix). DiskMeasurer.cs reads sizes and
# attributes only; any other use of these words would fail here and be a reason to look, not to widen the rule.
FILE_BANS=(
  'Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|\b(Replace|CopyTo|Delete|MoveTo|Create[A-Za-z]*|Open[A-Za-z]*|AppendText|Encrypt|Decrypt|SetAccessControl)\b'
  'Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|\b(Attributes|CreationTime[A-Za-z]*|LastWriteTime[A-Za-z]*|LastAccessTime[A-Za-z]*|IsReadOnly)\b'
)
# The one read the file needs: the attributes of a directory entry, on a line of its own (a whole-line match, so nothing else rides along).
FILE_BAN_EXEMPT='^[^:]+:[0-9]+:[[:space:]]*attrs = entry\.Attributes;[[:space:]]*$'

hits=0
report() { echo "$1"; hits=$((hits + $(echo "$1" | wc -l))); }
uncommented() { grep -vE '^[^:]+:[0-9]+:\s*(//|<!--)'; }
for p in "${FORBIDDEN[@]}"; do
  if out=$(grep -rnE "${INCLUDES[@]}" "$p" "$SRC" | uncommented); then report "$out"; fi
done
for rule in "${BOUND[@]}"; do
  place="${rule%%|*}"; p="${rule#*|}"
  if out=$(grep -rnE "${INCLUDES[@]}" "$p" "$SRC" | uncommented | while IFS= read -r line; do
             rel="${line#"$SRC"/}"; file="${rel%%:*}"
             if [[ "$place" == */ ]]; then [[ "$file" == "$place"* ]] && continue; else [[ "$file" == "$place" ]] && continue; fi
             echo "$line"
           done | grep .); then
    report "$out"
  fi
done
for rule in "${FILE_BANS[@]}"; do
  place="${rule%%|*}"; p="${rule#*|}"
  if out=$(grep -rnE "${INCLUDES[@]}" "$p" "$SRC" | uncommented | sort | while IFS= read -r line; do
             rel="${line#"$SRC"/}"; file="${rel%%:*}"
             if [[ "$file" == "$place" ]] && ! [[ "${line#"$SRC"/}" =~ $FILE_BAN_EXEMPT ]]; then echo "$line"; fi
           done | grep .); then
    report "$out"
  fi
done
if [ "$hits" -gt 0 ]; then echo "FAIL: $hits forbidden or misplaced use(s) in $SRC"; exit 1; fi
echo "PASS: no forbidden or misplaced use in $SRC"
