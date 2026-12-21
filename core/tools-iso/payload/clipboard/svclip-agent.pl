#!/usr/bin/perl
# SVMetal v0.7.9.1-hotfix.1 — macOS Guest Bidirectional Plain-Text Clipboard Agent (Zero-CLT Perl Engine)
#
# Uses ONLY macOS built-in /usr/bin/perl core modules + native /usr/bin/pbcopy & /usr/bin/pbpaste.
# Requires NO Xcode Command Line Tools, NO Swift compiler, NO third-party kext, NO SIP changes,
# NO network access, and NEVER logs clipboard plaintext.
#
# Hotfix.1 root-cause fix:
#   - Removes fatal `&POSIX::B115200` call (Perl's POSIX module only exports baud macros up to B38400;
#     calling &POSIX::B115200 threw fatal die exiting with stale errno=29 ESPIPE before serial open completed).
#   - Wraps termios setup in eval with Darwin numeric 115200 -> POSIX::B38400 -> /bin/stty fallback,
#     proper O_NONBLOCK + VMIN=1/VTIME=0 raw mode, tcflush, ping/pong handshake, reconnect backoff,
#     zero-read debounce, dynamic UID UTF-8 encoding, and global fatal error logging.

use strict;
use warnings;
use Fcntl qw(O_RDWR O_NOCTTY O_NONBLOCK F_GETFL F_SETFL);
use IO::Select;
use POSIX qw(:termios_h :errno_h strftime);
use MIME::Base64 qw(encode_base64 decode_base64);
use Digest::SHA qw(sha256_hex);
use JSON::PP qw(encode_json decode_json);
use Time::HiRes qw(time usleep);

# Enforce UTF-8 for macOS pbcopy/pbpaste dynamically matching current user's real UID
$ENV{LANG}   = 'en_US.UTF-8';
$ENV{LC_ALL} = 'en_US.UTF-8';
$ENV{__CF_USER_TEXT_ENCODING} = sprintf('0x%X:0x8000100:0x8000100', $<);

my $AGENT_VERSION    = 'v0.7.9.1-hotfix.1';
my $MAX_TEXT_BYTES   = 1024 * 1024; # 1 MiB UTF-8 safety cap
my $MAX_LINE_BYTES   = int($MAX_TEXT_BYTES * 1.45) + 4096;
my $PROTOCOL_VERSION = 1;
my $POLL_INTERVAL    = 0.18;        # seconds
my $SUPPRESS_WINDOW  = 0.60;        # seconds
my $PING_INTERVAL    = 30.0;        # periodic health ping when idle

my $explicit_dev = undef;
my $log_path     = "$ENV{HOME}/Library/Logs/svclip-agent.log";
my $use_stderr   = 0;
my $self_test    = 0;

for (my $i = 0; $i < @ARGV; $i++) {
    if ($ARGV[$i] eq '--device' && $i + 1 < @ARGV) {
        $explicit_dev = $ARGV[++$i];
    } elsif ($ARGV[$i] eq '--log' && $i + 1 < @ARGV) {
        $log_path = $ARGV[++$i];
        $use_stderr = 0;
    } elsif ($ARGV[$i] eq '--stderr') {
        $use_stderr = 1;
    } elsif ($ARGV[$i] eq '--self-test') {
        $self_test = 1;
    }
}

my $running = 1;
my $ser_fh  = undef;

$SIG{INT}  = sub { $running = 0; };
$SIG{TERM} = sub { $running = 0; };
$SIG{PIPE} = 'IGNORE';

sub log_info {
    my ($msg) = @_;
    my $ts = strftime('%Y-%m-%dT%H:%M:%S', localtime());
    my $line = "$ts [svclip-mac-pl] $msg\n";
    if ($use_stderr || !defined($log_path)) {
        print STDERR $line;
        return;
    }
    if (open(my $lf, '>>', $log_path)) {
        print $lf $line;
        close($lf);
    } else {
        print STDERR $line;
    }
}

$SIG{__DIE__} = sub {
    my ($err) = @_;
    return if $^S; # Ignore exceptions caught inside eval {}
    $err =~ s/[\r\n]+/ /g;
    log_info("FATAL uncaught exception: $err");
    die $err;
};

sub normalize_lf {
    my ($bytes) = @_;
    $bytes =~ s/\r\n/\n/g;
    $bytes =~ s/\r/\n/g;
    return $bytes;
}

sub read_mac_clipboard {
    $! = 0;
    open(my $ph, '-|', '/usr/bin/pbpaste') or return undef;
    binmode($ph, ':raw');
    local $/ = undef;
    my $data = <$ph>;
    close($ph);
    $! = 0;
    return defined($data) ? $data : '';
}

sub write_mac_clipboard {
    my ($bytes) = @_;
    $! = 0;
    open(my $ph, '|-', '/usr/bin/pbcopy') or return 0;
    binmode($ph, ':raw');
    my $w = print $ph $bytes;
    my $ok = close($ph);
    $! = 0;
    return ($w && $ok) ? 1 : 0;
}

sub find_serial_device {
    return $explicit_dev if defined($explicit_dev) && -e $explicit_dev;
    return '/dev/cu.usbserial-SVCLIP077' if -e '/dev/cu.usbserial-SVCLIP077';
    opendir(my $dh, '/dev') or return undef;
    my @matches = sort grep { /^cu\.usbserial/ } readdir($dh);
    closedir($dh);
    return @matches ? "/dev/$matches[0]" : undef;
}

sub configure_serial_raw {
    my ($fh, $path) = @_;
    my $fd = fileno($fh);
    return (0, 'invalid_fd') unless defined($fd) && $fd >= 0;

    # Ensure O_NONBLOCK is active on the descriptor
    eval {
        my $fl = fcntl($fh, F_GETFL, 0);
        fcntl($fh, F_SETFL, $fl | O_NONBLOCK) if defined($fl);
    };

    my $applied_baud = 'unchanged';
    my $tio_ok = 0;

    eval {
        $! = 0;
        my $tio = POSIX::Termios->new();
        if ($tio->getattr($fd)) {
            $tio->setiflag(0);
            $tio->setoflag(0);
            $tio->setlflag(0);
            my $cflag = $tio->getcflag();
            $cflag |= (CS8 | CREAD | CLOCAL);
            $cflag &= ~(PARENB | CSTOPB);
            $tio->setcflag($cflag);
            # POSIX non-blocking raw read semantics: VMIN=1, VTIME=0 prevents spurious 0-byte EOF reads
            eval {
                $tio->setcc(&POSIX::VMIN, 1);
                $tio->setcc(&POSIX::VTIME, 0);
            };

            # NEVER call &POSIX::B115200 (not defined in standard Perl POSIX.xs -> fatal die!)
            # On macOS (darwin), speed_t values are literal numeric baud rates (115200).
            my $set_ok = 0;
            if ($^O eq 'darwin') {
                $! = 0;
                $set_ok = eval {
                    $tio->setispeed(115200);
                    $tio->setospeed(115200);
                    $tio->setattr($fd, &POSIX::TCSANOW) ? 1 : 0;
                } || 0;
                $applied_baud = '115200' if $set_ok;
            }
            if (!$set_ok) {
                $! = 0;
                $set_ok = eval {
                    $tio->setispeed(&POSIX::B38400);
                    $tio->setospeed(&POSIX::B38400);
                    $tio->setattr($fd, &POSIX::TCSANOW) ? 1 : 0;
                } || 0;
                $applied_baud = '38400' if $set_ok;
            }
            if (!$set_ok) {
                # Final Termios fallback: apply raw flags keeping current speed
                $! = 0;
                $set_ok = $tio->setattr($fd, &POSIX::TCSANOW) ? 1 : 0;
                $applied_baud = 'default' if $set_ok;
            }
            $tio_ok = $set_ok ? 1 : 0;
        }
        # Discard any stale pre-connection bytes so first JSON line parses cleanly
        eval { POSIX::tcflush($fd, &POSIX::TCIOFLUSH); };
    };
    if ($@) {
        log_info("warn termios eval error: $@");
    }

    # Belt-and-suspenders macOS /bin/stty fallback if POSIX::Termios failed
    if (!$tio_ok && $^O eq 'darwin' && -x '/bin/stty' && defined($path) && -c $path) {
        my $rc = system('/bin/stty', '-f', $path, '115200', 'raw', '-echo', 'cs8', '-parenb', '-cstopb', 'clocal', 'cread');
        if ($rc == 0) {
            $tio_ok = 1;
            $applied_baud = '115200(stty)';
        }
    }

    $! = 0;
    return ($tio_ok, $applied_baud);
}

sub open_serial_port {
    my ($path) = @_;
    $! = 0;
    my $fh;
    if (!sysopen($fh, $path, O_RDWR | O_NOCTTY | O_NONBLOCK)) {
        my $err = "$!";
        log_info("warn sysopen($path) failed: $err");
        return (undef, 0, 'none');
    }
    binmode($fh, ':raw');
    $! = 0;
    my ($raw_ok, $baud) = configure_serial_raw($fh, $path);
    return ($fh, $raw_ok, $baud);
}

sub write_all {
    my ($fh, $bytes) = @_;
    return 0 unless defined($fh);
    my $len = length($bytes);
    my $off = 0;
    my $retries = 0;
    while ($off < $len && $running) {
        $! = 0;
        my $n = syswrite($fh, $bytes, $len - $off, $off);
        if (defined($n) && $n > 0) {
            $off += $n;
            $retries = 0;
        } elsif (!defined($n) && ($! == EAGAIN || $! == EWOULDBLOCK || $! == EINTR)) {
            $retries++;
            return 0 if $retries > 200;
            usleep(5000);
        } else {
            log_info("warn serial syswrite failed: $!");
            return 0;
        }
    }
    return $off == $len ? 1 : 0;
}

my $tx_seq          = 0;
my $last_sent_sha   = undef;
my $last_remote_sha = undef;
my $last_remote_at  = 0;
my $pong_logged     = 0;

sub make_clip_frame {
    my ($canonical_bytes, $seq) = @_;
    my $len = length($canonical_bytes);
    return undef if $len > $MAX_TEXT_BYTES;
    my $sha = sha256_hex($canonical_bytes);
    return encode_json({
        v      => $PROTOCOL_VERSION,
        t      => 'clip',
        origin => 'mac',
        seq    => $seq,
        len    => $len,
        sha    => $sha,
        b64    => encode_base64($canonical_bytes, ''),
    }) . "\n";
}

sub handle_line {
    my ($line, $fh, $write_cb) = @_;
    $write_cb ||= \&write_mac_clipboard;
    return if !defined($line) || length($line) == 0 || length($line) > $MAX_LINE_BYTES;
    my $obj = eval { decode_json($line) };
    return if $@ || ref($obj) ne 'HASH';
    return unless defined($obj->{v}) && $obj->{v} == $PROTOCOL_VERSION;

    my $type = $obj->{t} // '';
    if ($type eq 'ping') {
        write_all($fh, "{\"v\":1,\"t\":\"pong\",\"origin\":\"mac\"}\n");
        return;
    }
    if ($type eq 'pong') {
        if (!$pong_logged) {
            $pong_logged = 1;
            log_info("handshake ok: received pong from win");
        }
        return;
    }
    return unless $type eq 'clip' && ($obj->{origin} // '') eq 'win';
    my $b64 = $obj->{b64};
    return unless defined($b64) && !ref($b64);

    my $raw = decode_base64($b64);
    my $len = length($raw);
    if ($len > $MAX_TEXT_BYTES) {
        log_info("drop win->mac oversized bytes=$len");
        return;
    }
    my $raw_sha = sha256_hex($raw);
    if (defined($obj->{sha}) && $obj->{sha} ne $raw_sha) {
        log_info("drop win->mac sha mismatch");
        return;
    }

    my $canonical = normalize_lf($raw);
    my $canon_sha = sha256_hex($canonical);
    if ((defined($last_remote_sha) && $canon_sha eq $last_remote_sha)
        || (defined($last_sent_sha) && $canon_sha eq $last_sent_sha)) {
        log_info("skip dup win->mac bytes=$len sha=" . substr($canon_sha, 0, 8));
        return;
    }

    if ($write_cb->($canonical)) {
        $last_remote_sha = $canon_sha;
        $last_sent_sha   = $canon_sha;
        $last_remote_at  = time();
        log_info("sync win->mac bytes=$len sha=" . substr($canon_sha, 0, 8));
    } else {
        log_info("warn win->mac pbcopy failed");
    }
}

sub poll_local_clipboard {
    my ($fh, $read_cb) = @_;
    $read_cb ||= \&read_mac_clipboard;
    my $raw = $read_cb->();
    return unless defined($raw) && length($raw) > 0;
    my $canonical = normalize_lf($raw);
    my $len = length($canonical);
    my $sha = sha256_hex($canonical);

    return if defined($last_sent_sha) && $sha eq $last_sent_sha;
    return if defined($last_remote_sha) && $sha eq $last_remote_sha;
    return if defined($last_remote_sha) && $sha eq $last_remote_sha && (time() - $last_remote_at) < $SUPPRESS_WINDOW;

    if ($len > $MAX_TEXT_BYTES) {
        $last_sent_sha = $sha;
        log_info("drop mac->win oversized bytes=$len");
        return;
    }

    $tx_seq++;
    my $frame = make_clip_frame($canonical, $tx_seq);
    if (defined($frame) && write_all($fh, $frame)) {
        $last_sent_sha = $sha;
        log_info("sync mac->win bytes=$len sha=" . substr($sha, 0, 8));
    }
}

sub run_self_test {
    require IO::Socket::INET;
    $use_stderr = 1;
    log_info("running self-test ($AGENT_VERSION)");

    # 1. Verify NO fatal POSIX::B115200 macro usage & verify Termios helper handles non-tty cleanly
    pipe(my $pr, my $pw) or die "pipe failed: $!";
    $! = ESPIPE; # Simulate exact stale ESPIPE=29 condition from real macOS bug!
    my ($raw_ok, $baud) = configure_serial_raw($pr, '/dev/null');
    close($pr); close($pw);
    die "configure_serial_raw crashed or leaked" if $@;

    # 2. Full bidirectional protocol + dedup + no-loop + Unicode/Emoji + ping/pong over loopback TCP
    my $srv = IO::Socket::INET->new(LocalAddr => '127.0.0.1', LocalPort => 0, Listen => 1, ReuseAddr => 1)
        or die "listen failed: $!";
    my $port = $srv->sockport();
    my $cli = IO::Socket::INET->new(PeerAddr => '127.0.0.1', PeerPort => $port, Proto => 'tcp')
        or die "connect failed: $!";
    my $peer = $srv->accept() or die "accept failed: $!";
    $cli->blocking(0);
    $peer->blocking(1);

    my $mock_clip = '';
    my $write_count = 0;
    my $mock_read  = sub { return $mock_clip; };
    my $mock_write = sub { $mock_clip = $_[0]; $write_count++; return 1; };

    # 2a. Ping -> Pong
    handle_line('{"v":1,"t":"ping","origin":"win"}', $cli, $mock_write);
    my $pong_line = <$peer>;
    die "missing pong" unless defined($pong_line) && $pong_line =~ /"t":"pong"/;

    # 2b. Win -> Mac (Chinese + Emoji + multiline + CRLF -> LF)
    my $win_txt = "你好 SVMetal 热修复 🎹\r\nline2: echo \"ok\"\r\n";
    my $exp_lf  = "你好 SVMetal 热修复 🎹\nline2: echo \"ok\"\n";
    my $win_frame = encode_json({
        v => 1, t => 'clip', origin => 'win', seq => 1,
        len => length($win_txt), sha => sha256_hex($win_txt),
        b64 => encode_base64($win_txt, ''),
    });
    handle_line($win_frame, $cli, $mock_write);
    die "win->mac mismatch" unless $mock_clip eq $exp_lf && $write_count == 1;

    # 2c. Duplicate win->mac must be skipped & mac poll must NOT echo back!
    handle_line($win_frame, $cli, $mock_write);
    die "dup win->mac not skipped" unless $write_count == 1;
    poll_local_clipboard($cli, $mock_read);

    # 2d. Mac -> Win (Unicode + multiline)
    $mock_clip = "macOS 回传测试 ✅\n第二行代码";
    poll_local_clipboard($cli, $mock_read);
    my $mac_line = <$peer>;
    my $decoded = decode_json($mac_line);
    die "mac->win bad origin" unless $decoded->{origin} eq 'mac';
    die "mac->win content mismatch" unless decode_base64($decoded->{b64}) eq $mock_clip;

    # 2e. Malformed JSON & bad SHA must never crash
    handle_line('{broken json', $cli, $mock_write);
    handle_line('{"v":1,"t":"clip","origin":"win","sha":"deadbeef","b64":"YWJj"}', $cli, $mock_write);

    close($cli); close($peer); close($srv);
    print "SVCLIP_AGENT_PL_SELF_TEST PASS ($AGENT_VERSION)\n";
    return 0;
}

if ($self_test) {
    exit(run_self_test());
}

# Seed initial clipboard hash so pre-existing clipboard isn't spuriously pushed on launch
my $init_clip = read_mac_clipboard();
if (defined($init_clip) && length($init_clip) > 0) {
    $last_sent_sha = sha256_hex(normalize_lf($init_clip));
}

log_info("starting zero-CLT macOS clipboard agent ($AGENT_VERSION uid=$< os=$^O)");

my $backoff_us = 500_000; # 0.5s -> up to 5s exponential backoff on open failures
my $missing_logged = 0;

while ($running) {
    my $dev = find_serial_device();
    if (!defined($dev)) {
        if (!$missing_logged) {
            log_info("waiting for /dev/cu.usbserial* device...");
            $missing_logged = 1;
        }
        usleep($backoff_us);
        $backoff_us = $backoff_us < 5_000_000 ? ($backoff_us * 2) : 5_000_000;
        next;
    }
    $missing_logged = 0;

    my ($fh, $raw_ok, $baud) = open_serial_port($dev);
    if (!defined($fh)) {
        usleep($backoff_us);
        $backoff_us = $backoff_us < 5_000_000 ? ($backoff_us * 2) : 5_000_000;
        next;
    }

    $ser_fh = $fh;
    $backoff_us = 500_000;
    $pong_logged = 0;
    log_info("opened serial device $dev (raw=$raw_ok baud=$baud)");

    # Immediately send protocol ping to verify live bidirectional link with Windows host
    write_all($ser_fh, "{\"v\":1,\"t\":\"ping\",\"origin\":\"mac\"}\n");

    my $sel = IO::Select->new($ser_fh);
    my $buf = '';
    my $next_poll = time() + $POLL_INTERVAL;
    my $next_ping = time() + $PING_INTERVAL;
    my $zero_reads = 0;

    while ($running) {
        my $now = time();
        my $wait = $next_poll - $now;
        $wait = 0.02 if $wait < 0.02;
        $wait = $POLL_INTERVAL if $wait > $POLL_INTERVAL;

        if ($sel->can_read($wait)) {
            $! = 0;
            my $chunk = '';
            my $n = sysread($ser_fh, $chunk, 4096);
            if (defined($n) && $n > 0) {
                $zero_reads = 0;
                $buf .= $chunk;
                if (length($buf) > ($MAX_LINE_BYTES * 2)) {
                    $buf = '';
                    log_info("warn dropped oversized serial rx buffer");
                }
                while ((my $idx = index($buf, "\n")) >= 0) {
                    my $line = substr($buf, 0, $idx);
                    $buf = substr($buf, $idx + 1);
                    $line =~ s/\r$//;
                    handle_line($line, $ser_fh) if length($line) > 0;
                }
            } elsif (defined($n) && $n == 0) {
                $zero_reads++;
                if (!-e $dev || $zero_reads >= 3) {
                    log_info("serial EOF on $dev (zero_reads=$zero_reads); reconnecting");
                    last;
                }
                usleep(50_000);
            } elsif ($! != EAGAIN && $! != EWOULDBLOCK && $! != EINTR) {
                log_info("serial sysread error on $dev: $!; reconnecting");
                last;
            }
        }

        if (time() >= $next_poll) {
            eval { poll_local_clipboard($ser_fh); };
            log_info("warn poll_local_clipboard error: $@") if $@;
            $next_poll = time() + $POLL_INTERVAL;
        }
        if (time() >= $next_ping) {
            if (!write_all($ser_fh, "{\"v\":1,\"t\":\"ping\",\"origin\":\"mac\"}\n")) {
                log_info("serial keepalive write failed on $dev; reconnecting");
                last;
            }
            $next_ping = time() + $PING_INTERVAL;
        }
    }

    close($ser_fh) if defined($ser_fh);
    $ser_fh = undef;
    log_info("closed serial device $dev");
    usleep(500_000) if $running;
}

log_info("agent stopped cleanly");
exit(0);
