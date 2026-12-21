#!/usr/bin/perl
# SVMetal v0.7.9.1 — Zero-CLT macOS File Drag-and-Drop Receiver Agent
# Uses ONLY macOS built-in /usr/bin/perl core modules (no Xcode CLT, no sudo, no SIP change, no kext).
# Connects to host SVTransfer over QEMU user-mode NAT (default http://10.0.2.2:18090).

use strict;
use warnings;
use IO::Socket::INET;
use JSON::PP qw(encode_json decode_json);
use Digest::SHA;
use File::Path qw(make_path remove_tree);
use File::Basename qw(dirname);
use POSIX qw(strftime ENOSPC EACCES EPERM);

my $HOST      = $ENV{SVDROP_HOST}   || '10.0.2.2';
my $PORT      = $ENV{SVDROP_PORT}   || 18090;
my $OVERRIDE  = $ENV{SVDROP_TARGET} || ''; # optional override: desktop | downloads | dedicated
my $LOG_PATH  = $ENV{SVDROP_LOG}    || "$ENV{HOME}/Library/Logs/svdrop-agent.log";
my $CHUNK_SZ  = 512 * 1024; # 512 KiB streaming chunks (constant O(1) RAM)

my $running = 1;
$SIG{INT}  = sub { $running = 0; };
$SIG{TERM} = sub { $running = 0; };
$SIG{PIPE} = 'IGNORE';

sub log_msg {
    my ($msg) = @_;
    my $ts = strftime('%Y-%m-%dT%H:%M:%S', localtime());
    my $line = "$ts [svdrop-macos] $msg\n";
    if (open my $fh, '>>', $LOG_PATH) {
        print $fh $line;
        close $fh;
    } else {
        print STDERR $line;
    }
}

sub notify_macos {
    my ($title, $body) = @_;
    $title =~ s/["\\]/ /g;
    $body  =~ s/["\\]/ /g;
    if (-x '/usr/bin/osascript') {
        system('/usr/bin/osascript', '-e', qq{display notification "$body" with title "$title"});
    }
}

sub http_json {
    my ($method, $path, $payload, $timeout) = @_;
    $timeout ||= 10;
    my $sock = IO::Socket::INET->new(
        PeerAddr => $HOST,
        PeerPort => $PORT,
        Proto    => 'tcp',
        Timeout  => $timeout,
    ) or return (0, undef, "connect failed: $!");
    $sock->timeout($timeout);

    my $body = defined($payload) ? encode_json($payload) : '';
    my $req = "$method $path HTTP/1.1\r\n"
            . "Host: $HOST:$PORT\r\n"
            . "Connection: close\r\n";
    if ($method eq 'POST') {
        $req .= "Content-Type: application/json\r\n"
              . "Content-Length: " . length($body) . "\r\n";
    }
    $req .= "\r\n$body";
    print $sock $req;

    my $raw = '';
    while (1) {
        my $buf = '';
        my $n = sysread($sock, $buf, 65536);
        last if !defined($n) || $n == 0;
        $raw .= $buf;
    }
    close $sock;

    my ($hdr, $resp_body) = split(/\r\n\r\n/, $raw, 2);
    return (0, undef, 'malformed http response') unless defined $hdr;
    my ($status_line) = split(/\r\n/, $hdr, 2);
    my $status = ($status_line =~ m{^HTTP/\d+\.\d+\s+(\d+)}) ? int($1) : 0;
    my $obj;
    if (defined($resp_body) && length($resp_body) > 0) {
        eval { $obj = decode_json($resp_body); };
    }
    return ($status, $obj, undef);
}

sub sanitize_rel_path {
    my ($p) = @_;
    return undef if !defined($p) || $p eq '' || $p =~ /\x00/ || $p =~ /\\/;
    return undef if $p =~ m{^/} || $p =~ m{^[A-Za-z]:};
    my @parts = grep { $_ ne '' } split(m{/}, $p);
    return undef unless @parts;
    for my $seg (@parts) {
        return undef if $seg eq '.' || $seg eq '..' || $seg =~ /[\x00-\x1f]/;
    }
    return join('/', @parts);
}

sub test_dir_writable {
    my ($dir) = @_;
    eval { make_path($dir) unless -d $dir; };
    return (0, $@ || $!) unless -d $dir;
    my $probe = "$dir/.svdrop_probe_$$";
    if (open my $fh, '>', $probe) {
        close $fh;
        unlink $probe;
        return (1, '');
    }
    return (0, "$!");
}

sub resolve_destination {
    my ($target_key) = @_;
    $target_key = $OVERRIDE if $OVERRIDE ne '';
    $target_key ||= 'desktop';

    my $home = $ENV{HOME} || '/tmp';
    my $wanted = ($target_key eq 'downloads') ? "$home/Downloads"
               : ($target_key eq 'dedicated') ? "$home/SVMetal-Drops"
               :                                "$home/Desktop";

    my ($ok, $err) = test_dir_writable($wanted);
    return ($wanted, '') if $ok;

    # Respect macOS TCC privacy restrictions — NEVER bypass SIP/TCC; fall back cleanly to ~/SVMetal-Drops
    my $fallback = "$home/SVMetal-Drops";
    my ($fok, $ferr) = test_dir_writable($fallback);
    if ($fok) {
        my $notice = "macOS 隐私权限受限 ($wanted: $err)，已自动回退至专用目录 $fallback。"
                   . "如需直接保存到桌面，请在「系统设置 → 隐私与安全性 → 文件与文件夹」中授权。";
        log_msg("TCC fallback: $notice");
        notify_macos('SVMetal 文件拖拽权限提示', "桌面受限，已改存至 ~/SVMetal-Drops");
        return ($fallback, $notice);
    }
    return (undef, "目标目录不可写 ($wanted: $err; fallback $fallback: $ferr)");
}

sub free_bytes_for_dir {
    my ($dir) = @_;
    my $out = `/bin/df -k "\Q$dir\E" 2>/dev/null`;
    my @lines = split(/\n/, $out || '');
    return undef if @lines < 2;
    my @cols = split(/\s+/, $lines[1]);
    return undef unless defined($cols[3]) && $cols[3] =~ /^\d+$/;
    return int($cols[3]) * 1024;
}

sub unique_dest_name {
    my ($dest_dir, $name) = @_;
    my $cand = $name;
    my $idx = 1;
    while (-e "$dest_dir/$cand" || -l "$dest_dir/$cand") {
        if ($name =~ /^(.+?)(\.[^.\/]+)$/) {
            $cand = "$1 ($idx)$2";
        } else {
            $cand = "$name ($idx)";
        }
        $idx++;
    }
    return $cand;
}

sub stream_download_file {
    my ($tid, $file_idx, $expected_size, $expected_sha, $part_path) = @_;
    my $sock = IO::Socket::INET->new(
        PeerAddr => $HOST,
        PeerPort => $PORT,
        Proto    => 'tcp',
        Timeout  => 30,
    ) or return (0, 'NET_ERROR', "连接宿主传输服务失败: $!");
    $sock->timeout(30);

    my $req = "GET /api/tasks/$tid/files/$file_idx HTTP/1.1\r\n"
            . "Host: $HOST:$PORT\r\n"
            . "Connection: close\r\n\r\n";
    print $sock $req;

    # Read HTTP response headers
    my $hdr_buf = '';
    my $body_prefix = '';
    while (1) {
        my $tmp = '';
        my $n = sysread($sock, $tmp, 4096);
        if (!defined($n) || $n == 0) {
            close $sock;
            return (0, 'STREAM_EOF', '宿主连接意外中断');
        }
        $hdr_buf .= $tmp;
        if ((my $pos = index($hdr_buf, "\r\n\r\n")) >= 0) {
            $body_prefix = substr($hdr_buf, $pos + 4);
            $hdr_buf     = substr($hdr_buf, 0, $pos);
            last;
        }
        if (length($hdr_buf) > 65536) {
            close $sock;
            return (0, 'PROTO_ERROR', 'HTTP 响应头过长');
        }
    }

    my ($status_line) = split(/\r\n/, $hdr_buf, 2);
    my $status = ($status_line =~ m{^HTTP/\d+\.\d+\s+(\d+)}) ? int($1) : 0;
    if ($status == 409) {
        close $sock;
        return (0, 'CANCELLED', '传输已被取消或源文件变更');
    }
    if ($status != 200) {
        close $sock;
        return (0, "HTTP_$status", "宿主返回 HTTP $status");
    }

    my $dir = dirname($part_path);
    eval { make_path($dir) unless -d $dir; };
    open my $out, '>:raw', $part_path
        or do { close $sock; return (0, 'EACCES', "无法创建临时文件: $!"); };

    my $sha = Digest::SHA->new(256);
    my $written = 0;

    my $write_chunk = sub {
        my ($data) = @_;
        return 1 if length($data) == 0;
        my $ok = print $out $data;
        if (!$ok) {
            my $errno = $! + 0;
            my $code  = ($errno == ENOSPC) ? 'ENOSPC' : 'IO_WRITE_ERROR';
            return (0, $code, "写入磁盘失败: $!");
        }
        $sha->add($data);
        $written += length($data);
        return (1, '', '');
    };

    if (length($body_prefix) > 0) {
        my ($wok, $wcode, $wmsg) = $write_chunk->($body_prefix);
        if (!$wok) {
            close $out; close $sock; unlink $part_path;
            return (0, $wcode, $wmsg);
        }
    }

    while ($written < $expected_size) {
        if (!$running) {
            close $out; close $sock; unlink $part_path;
            return (0, 'CANCELLED', '代理正在停止');
        }
        my $buf = '';
        my $need = $expected_size - $written;
        $need = $CHUNK_SZ if $need > $CHUNK_SZ;
        my $n = sysread($sock, $buf, $need);
        if (!defined($n) || $n == 0) {
            close $out; close $sock; unlink $part_path;
            return (0, 'STREAM_TRUNCATED', "文件流提前结束 ($written / $expected_size bytes)");
        }
        my ($wok, $wcode, $wmsg) = $write_chunk->($buf);
        if (!$wok) {
            close $out; close $sock; unlink $part_path;
            return (0, $wcode, $wmsg);
        }
    }

    close $out or do {
        my $errno = $! + 0;
        close $sock; unlink $part_path;
        return (0, ($errno == ENOSPC ? 'ENOSPC' : 'IO_CLOSE_ERROR'), "刷盘失败: $!");
    };
    close $sock;

    my $actual_sha = lc($sha->hexdigest);
    if ($actual_sha ne lc($expected_sha)) {
        unlink $part_path;
        return (0, 'SHA256_MISMATCH', "SHA-256 校验不匹配 ($actual_sha != $expected_sha)");
    }
    chmod 0644, $part_path; # Never auto-execute received files
    return (1, '', '');
}

sub process_task {
    my ($manifest) = @_;
    my $tid         = $manifest->{task_id}     || return;
    my $target_key  = $manifest->{target_dir}  || 'desktop';
    my $total_bytes = $manifest->{total_bytes} || 0;
    my $dirs        = $manifest->{dirs}        || [];
    my $files       = $manifest->{files}       || [];
    my $root_names  = $manifest->{root_names}  || [];

    log_msg("start task=$tid files=" . scalar(@$files) . " bytes=$total_bytes target=$target_key");

    my ($dest_dir, $notice) = resolve_destination($target_key);
    if (!defined($dest_dir)) {
        http_json('POST', "/api/tasks/$tid/error", { code => 'EACCES', message => $notice });
        return;
    }

    # Check free disk space with 16 MiB headroom
    my $free = free_bytes_for_dir($dest_dir);
    if (defined($free) && $free < ($total_bytes + 16 * 1024 * 1024)) {
        my $msg = sprintf("macOS 目标磁盘剩余空间不足（可用 %.1f MB，需要 %.1f MB）", $free / 1048576, $total_bytes / 1048576);
        log_msg("ENOSPC task=$tid: $msg");
        http_json('POST', "/api/tasks/$tid/error", { code => 'ENOSPC', message => $msg });
        return;
    }

    # Stage everything in a hidden sibling directory on the SAME volume for atomic rename on completion
    my $stage = "$dest_dir/.svdrop_stage_$tid";
    eval { make_path($stage); };
    if ($@ || !-d $stage) {
        http_json('POST', "/api/tasks/$tid/error", { code => 'EACCES', message => "无法创建暂存目录: $@" });
        return;
    }

    # Create declared directories (including empty directories)
    for my $d (@$dirs) {
        my $safe = sanitize_rel_path($d);
        if (!defined($safe)) {
            remove_tree($stage);
            http_json('POST', "/api/tasks/$tid/error", { code => 'PATH_TRAVERSAL', message => "拒绝非法目录路径" });
            return;
        }
        eval { make_path("$stage/$safe"); };
        if ($@) {
            remove_tree($stage);
            http_json('POST', "/api/tasks/$tid/error", { code => 'IO_ERROR', message => "创建目录失败: $@" });
            return;
        }
    }

    # Stream each file to .svpart, verify SHA-256, rename inside stage
    for my $f (@$files) {
        my $idx  = $f->{index};
        my $rel  = sanitize_rel_path($f->{rel_path});
        my $size = $f->{size}   || 0;
        my $sha  = $f->{sha256} || '';
        if (!defined($rel)) {
            remove_tree($stage);
            http_json('POST', "/api/tasks/$tid/error", { code => 'PATH_TRAVERSAL', message => "拒绝非法文件路径" });
            return;
        }
        my $part_path  = "$stage/.svdrop.$tid.$idx.svpart";
        my $final_stage = "$stage/$rel";
        my ($ok, $ecode, $emsg) = stream_download_file($tid, $idx, $size, $sha, $part_path);
        if (!$ok) {
            remove_tree($stage);
            if ($ecode ne 'CANCELLED') {
                http_json('POST', "/api/tasks/$tid/error", { code => $ecode, message => $emsg });
            }
            log_msg("task=$tid aborted code=$ecode msg=$emsg");
            return;
        }
        my $parent = dirname($final_stage);
        eval { make_path($parent) unless -d $parent; };
        rename($part_path, $final_stage) or do {
            remove_tree($stage);
            http_json('POST', "/api/tasks/$tid/error", { code => 'IO_RENAME_ERROR', message => "提交临时文件失败: $!" });
            return;
        };
    }

    # Commit each top-level root item atomically into $dest_dir with non-overwriting auto-rename
    my @saved_paths;
    for my $rname (@$root_names) {
        my $safe_root = sanitize_rel_path($rname);
        next unless defined($safe_root) && -e "$stage/$safe_root";
        my $final_name = unique_dest_name($dest_dir, $safe_root);
        my $dest_path  = "$dest_dir/$final_name";
        if (!rename("$stage/$safe_root", $dest_path)) {
            remove_tree($stage);
            http_json('POST', "/api/tasks/$tid/error", { code => 'COMMIT_FAILED', message => "提交到目标位置失败: $!" });
            return;
        }
        push @saved_paths, $dest_path;
    }
    remove_tree($stage);

    http_json('POST', "/api/tasks/$tid/complete", {
        saved_paths     => \@saved_paths,
        destination_dir => $dest_dir,
        notice          => $notice,
    });
    log_msg("completed task=$tid saved=" . join(', ', @saved_paths));
    notify_macos('SVMetal 文件接收完成', "已保存 " . scalar(@saved_paths) . " 项至 $dest_dir");
}

log_msg("starting svdrop-agent server=http://$HOST:$PORT override_target=" . ($OVERRIDE || '(host-default)'));
my $seq = 0;
while ($running) {
    my ($status, $data, $err) = http_json('GET', "/api/poll?since=$seq&timeout=5", undef, 8);
    if ($status == 200 && ref($data) eq 'HASH') {
        $seq = $data->{seq} if defined($data->{seq});
        my $tasks = $data->{queued_tasks};
        if (ref($tasks) eq 'ARRAY' && @$tasks) {
            for my $m (@$tasks) {
                last unless $running;
                process_task($m);
            }
        }
    } else {
        select(undef, undef, undef, 1.0);
    }
}
log_msg("svdrop-agent stopped cleanly");
exit 0;
