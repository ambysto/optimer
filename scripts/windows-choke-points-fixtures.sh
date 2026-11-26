#!/usr/bin/env bash
# Proves Optimer's Windows tripwire:
# 1. A pass tree (every module-bound API inside its allowed module, plus comments) passes.
# 2. Every fail case (one forbidden or misplaced use each) fails on line 6.
# 3. windows/src itself passes.
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
S="$ROOT/scripts/windows-choke-points.sh"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

PASS_DIR="$TMP/pass"
mkdir -p \
  "$PASS_DIR/Ambysto.Optimer.Core/Cleanup" \
  "$PASS_DIR/Ambysto.Optimer.Core/Monitor" \
  "$PASS_DIR/Ambysto.Optimer.Core/Licensing" \
  "$PASS_DIR/Ambysto.Optimer.App"

cat > "$PASS_DIR/Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs" <<'EOF'
// IFileOperation allowed only here
namespace Ambysto.Optimer.Core.Cleanup;
internal sealed class ShellRecycler {
    // File.Delete("comment only");
    private const uint Flags = FOF_ALLOWUNDO;
    private IFileOperation? op;
    private IFileOperationProgressSink? sink;
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.Core/Cleanup/Cleaner.cs" <<'EOF'
namespace Ambysto.Optimer.Core.Cleanup;
public sealed class Cleaner {
    private SafetyGate? gate;
    private InUseChecker? inUse;
    internal void Run(IShellRecycler r) {
        r.MoveToRecycleBinAndVerify(null!);
        DeleteFileW("x");
        RemoveDirectoryW("y");
    }
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs" <<'EOF'
using System.IO;
namespace Ambysto.Optimer.Core.Cleanup;
internal static class DiskMeasurer {
    internal static long Size(string root) {
        long total = 0;
        foreach (FileSystemInfo e in new DirectoryInfo(root).EnumerateFileSystemInfos()) {
            if (e is FileInfo f) total += f.Length;
            FileAttributes attrs;
            attrs = entry.Attributes;
        }
        return total;
    }
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.Core/Cleanup/CleanupStore.cs" <<'EOF'
namespace Ambysto.Optimer.Core.Cleanup;
public sealed class CleanupStore {
    public void Go(CleanupSession s) => s.Approve([]);
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.Core/Monitor/AppQuitter.cs" <<'EOF'
namespace Ambysto.Optimer.Core.Monitor;
public sealed class AppQuitter {
    private const uint Msg = WM_CLOSE;
    internal static bool Send(nint hwnd) => PostMessageW(hwnd, Msg, 0, 0);
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.Core/Licensing/LoginItem.cs" <<'EOF'
namespace Ambysto.Optimer.Core.Licensing;
public sealed class LoginItem {
    public void Write(Microsoft.Win32.RegistryKey k) {
        k.SetValue("Ambysto Optimer", "x");
        k.DeleteValue("Ambysto Optimer");
    }
}
EOF

cat > "$PASS_DIR/Ambysto.Optimer.App/SystemLauncher.cs" <<'EOF'
namespace Ambysto.Optimer.App;
internal static class SystemLauncher {
    internal static void Open() {
        _ = Windows.System.Launcher.LaunchUriAsync(null!);
        _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo());
    }
}
EOF

bad=0
"$S" "$PASS_DIR" >/dev/null || { echo "WRONG: pass tree failed"; "$S" "$PASS_DIR"; bad=1; }

FAIL_CASES=(
  'file-delete|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|File.Delete("a");'
  'dir-delete|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|Directory.Delete("a", true);'
  'fileinfo|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|var f = new FileInfo("a");'
  'dirinfo|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|var d = new DirectoryInfo("a");'
  'filesysteminfo|Ambysto.Optimer.App/Program.cs|FileSystemInfo i = null!;'
  'fileinfo-delete-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").Delete();'
  'fileinfo-moveto-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").MoveTo("b");'
  'fileinfo-replace-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").Replace("b", null);'
  'fileinfo-copyto-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").CopyTo("b", true);'
  'delete-method-group-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|System.Action a = new FileInfo("a").Delete;'
  'attributes-write-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes = System.IO.FileAttributes.Normal;'
  'open-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|var s = new FileInfo("a").OpenWrite();'
  'fileinfo-other-folder-diskmeasurer|Ambysto.Optimer.Core/Monitor/DiskMeasurer.cs|var f = new FileInfo("a");'
  'fileinfo-app-diskmeasurer|Ambysto.Optimer.App/Cleanup/DiskMeasurer.cs|var f = new FileInfo("a");'
  'filesysteminfo-alias|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|using FSI = System.IO.FileSystemInfo;'
  'fileinfo-alias|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|using FI = System.IO.FileInfo;'
  'replace-space-after-dot|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a"). Replace("b", null);'
  'delete-space-after-dot|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new DirectoryInfo("a"). Delete(true);'
  'copyto-comment-between|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a")./**/CopyTo("b", true);'
  'attributes-and-assign|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes &= ~System.IO.FileAttributes.ReadOnly;'
  'attributes-or-assign|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes |= System.IO.FileAttributes.Hidden;'
  'isreadonly-initializer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|var f = new FileInfo("a") { IsReadOnly = false };'
  'lastwritetime-set|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.LastWriteTimeUtc = System.DateTime.UtcNow;'
  'create-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").Create();'
  'createtext-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|var w = new FileInfo("a").CreateText();'
  'appendtext-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|var w = new FileInfo("a").AppendText();'
  'encrypt-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").Encrypt();'
  'setaccesscontrol-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").SetAccessControl(null!);'
  "attributes-next-line|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|"$'e.Attributes\n        = System.IO.FileAttributes.Normal;'
  'attributes-comment-before-eq|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes/**/= System.IO.FileAttributes.Normal;'
  'attributes-parenthesised|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|(e.Attributes) = System.IO.FileAttributes.Normal;'
  'isreadonly-tuple|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|(e.IsReadOnly, _) = (false, 0);'
  'attributes-eol|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes ='
  'attributes-extra-on-exempt-line|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.Attributes = 0; attrs = entry.Attributes;'
  'moveto-method-group|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|System.Action<string> a = new FileInfo("a").MoveTo;'
  'decrypt-in-diskmeasurer|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|new FileInfo("a").Decrypt();'
  'exempt-line-then-write|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|attrs = entry.Attributes; entry.IsReadOnly = false;'
  'exempt-line-then-comment-write|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|attrs = entry.Attributes; entry.IsReadOnly = false; // read'
  'creationtime-set|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.CreationTimeUtc = System.DateTime.UtcNow;'
  'lastaccesstime-set|Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs|e.LastAccessTime = System.DateTime.UtcNow;'
  'shfileop|Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs|SHFileOperationW(0);'
  'empty-bin|Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs|SHEmptyRecycleBinW(0, null, 0);'
  'fofx-recycle|Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs|var x = FOFX_RECYCLEONDELETE;'
  'delete-on-close|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|var x = FileOptions.DeleteOnClose;'
  'process-kill|Ambysto.Optimer.Core/Monitor/AppQuitter.cs|proc.Kill();'
  'terminate-proc|Ambysto.Optimer.Core/Monitor/AppQuitter.cs|TerminateProcess(h, 0);'
  'end-task|Ambysto.Optimer.Core/Monitor/AppQuitter.cs|EndTask(hwnd, false, true);'
  'wm-quit|Ambysto.Optimer.Core/Monitor/AppQuitter.cs|var m = WM_QUIT;'
  'runas|Ambysto.Optimer.App/SystemLauncher.cs|var v = "runas";'
  'cf-hydrate|Ambysto.Optimer.Core/Cleanup/DuplicateInstallerScanner.cs|CfHydratePlaceholder(0, 0, 0, 0, 0);'
  'slr-update|Ambysto.Optimer.Core/Cleanup/LeanHandOff.cs|var f = SLR_UPDATE;'
  'ifileop-misplaced|Ambysto.Optimer.Core/Cleanup/Cleaner.cs|IFileOperation? op = null;'
  'deletefilew-misplaced|Ambysto.Optimer.Core/Cleanup/ShellRecycler.cs|DeleteFileW("x");'
  'move-verify-misplaced|Ambysto.Optimer.Core/Cleanup/CleanupStore.cs|r.MoveToRecycleBinAndVerify(null!);'
  'postmessage-misplaced|Ambysto.Optimer.App/Program.cs|PostMessageW(0, 0x0010, 0, 0);'
  'safetygate-misplaced|Ambysto.Optimer.Core/Monitor/MonitorSampler.cs|SafetyGate? g = null;'
  'approve-misplaced|Ambysto.Optimer.App/Program.cs|session.Approve(ids);'
  'reg-write-misplaced|Ambysto.Optimer.App/Program.cs|key.SetValue("a", "b");'
  'process-start-misplaced|Ambysto.Optimer.Core/Cleanup/LeanHandOff.cs|Process.Start("AmbystoLean.exe");'
)

n=0
for spec in "${FAIL_CASES[@]}"; do
  n=$((n + 1))
  name="${spec%%|*}"
  rest="${spec#*|}"
  rel="${rest%%|*}"
  code="${rest#*|}"
  case_dir="$TMP/fail/$name"
  mkdir -p "$(dirname "$case_dir/$rel")"
  printf '// line 1\n// line 2\n// line 3\n// line 4\nnamespace Test {\n    %s\n}\n' "$code" > "$case_dir/$rel"
  if out=$("$S" "$case_dir"); then
    echo "WRONG: $name passed"
    bad=1
  elif echo "$out" | grep -E '^/' | grep -vqE ':6:'; then
    echo "WRONG: $name failed on another line"
    echo "$out"
    bad=1
  fi
done

# A later-scanned file with a harmless match of the same words (string.Create, a string Replace) must not hide a hit in DiskMeasurer.cs.
HIDE="$TMP/fail/hidden-by-other-file"
mkdir -p "$HIDE/Ambysto.Optimer.Core/Cleanup" "$HIDE/Ambysto.Optimer.Core/Monitor"
printf '// line 1\n// line 2\n// line 3\n// line 4\nnamespace Test {\n    new FileInfo("a").Replace("b", null);\n}\n' > "$HIDE/Ambysto.Optimer.Core/Cleanup/DiskMeasurer.cs"
printf 'namespace Test {\n    string t = string.Create(1, 2, null!); string u = "a".Replace("b", "c");\n}\n' > "$HIDE/Ambysto.Optimer.Core/Monitor/Zeta.cs"
n=$((n + 1))
if "$S" "$HIDE" >/dev/null; then echo "WRONG: a hit in DiskMeasurer.cs was hidden by a match in another file"; bad=1; fi

"$S" >/dev/null || { echo "WRONG: windows/src fails"; "$S"; bad=1; }
[ "$bad" = 0 ] && echo "PASS: pass tree passes, $n of $n fail cases fail on line 6, windows/src passes" || { echo "FAIL"; exit 1; }
