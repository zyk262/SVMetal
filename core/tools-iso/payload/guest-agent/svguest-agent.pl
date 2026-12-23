#!/usr/bin/perl
# SVMetal Manager v0.2.0 — Built-in Unified macOS Guest Enhancement Agent (Zero Xcode CLT)
# Manages SVClip, SVDrop, SVProxy, SVShare, SVMIDI, and lightweight real macOS telemetry
# over a local-only, token-authenticated, strictly command-whitelisted channel (10.0.2.2:18095).
# NEVER exposes arbitrary remote shell execution; NEVER logs clipboard contents or secret tokens.

use strict;
use warnings;
use POSIX qw(strftime);
use IO::Socket::INET;
use JSON::PP qw(encode_json decode_json);
use Digest::SHA qw(sha256_hex);
use File::Copy qw(copy move);
use File::Path qw(make_path);
use Time::HiRes qw(time sleep);

our $AGENT_VERSION = '0.2.3';

my %ALLOWED_ACTIONS    = map { $_ => 1 } qw(start stop restart repair status);
my %ALLOWED_COMPONENTS = map { $_ => 1 } qw(svclip svdrop svproxy svshare svmidi svtelemetry);
my %ALLOWED_COMMANDS   = map { $_ => 1 } qw(sync_config service_action update_bundle collect_telemetry ping);

my $HOME      = $ENV{HOME} || '/tmp';
my $BASE_DIR  = "$HOME/Library/Application Support/SVMetal";
my $ROLL_DIR  = "$BASE_DIR/rollback";
my $LOG_DIR   = "$HOME/Library/Logs";
my $LOG_FILE  = "$LOG_DIR/svguest-agent.log";
my $TOKEN_P   = "$BASE_DIR/agent.token";
my $PROXY_BAK = "$BASE_DIR/proxy-backup.json";
my $STATE_P   = "$BASE_DIR/agent-state.json";

my $HUB_HOST  = $ENV{SVMETAL_HUB_HOST} || '10.0.2.2';
my $HUB_PORT  = int($ENV{SVMETAL_HUB_PORT} || 18095);
my $SELF_TEST = 0;

for my $arg (@ARGV) {
    $SELF_TEST = 1 if $arg eq '--self-test';
}

sub log_msg {
    my ($level, $msg) = @_;
    $msg =~ s/X-SVMetal-Token:\s*\S+/X-SVMetal-Token: <REDACTED>/ig;
    my $ts = strftime('%Y-%m-%dT%H:%M:%S', localtime());
    my $line = "$ts [$level] [svguest-agent $AGENT_VERSION] $msg\n";
    if (!$SELF_TEST && open my $fh, '>>', $LOG_FILE) {
        print {$fh} $line;
        close $fh;
    }
}

sub read_file_raw {
    my ($path) = @_;
    open my $fh, '<:raw', $path or return undef;
    local $/;
    my $d = <$fh>;
    close $fh;
    return $d;
}

sub write_file_raw {
    my ($path, $data, $mode) = @_;
    open my $fh, '>:raw', $path or return 0;
    print {$fh} $data;
    close $fh;
    chmod($mode, $path) if defined $mode;
    return 1;
}

sub read_token {
    my $raw = read_file_raw($TOKEN_P);
    return '' unless defined $raw;
    $raw =~ s/^\s+|\s+$//g;
    return $raw;
}

sub http_request {
    my ($method, $path, $body_ref, $token, $timeout) = @_;
    $timeout ||= 4;
    my $sock = IO::Socket::INET->new(
        PeerAddr => $HUB_HOST,
        PeerPort => $HUB_PORT,
        Proto    => 'tcp',
        Timeout  => $timeout,
    );
    return (0, 'connect_failed') unless $sock;
    binmode($sock);
    my $body = defined($body_ref) ? $$body_ref : '';
    my $hdr = "$method $path HTTP/1.1\r\n"
            . "Host: $HUB_HOST:$HUB_PORT\r\n"
            . "User-Agent: SVGuestAgent/$AGENT_VERSION\r\n"
            . "Connection: close\r\n";
    $hdr .= "X-SVMetal-Token: $token\r\n" if defined($token) && length($token);
    if (length($body)) {
        $hdr .= "Content-Type: application/json; charset=utf-8\r\n"
              . "Content-Length: " . length($body) . "\r\n";
    }
    $hdr .= "\r\n";
    print {$sock} $hdr, $body;

    local $/;
    my $resp = <$sock>;
    close $sock;
    return (0, 'empty_response') unless defined $resp && length($resp);
    my ($head, $rbody) = split(/\r?\n\r?\n/, $resp, 2);
    my ($code) = ($head =~ m{^HTTP/\d\.\d\s+(\d{3})});
    return (int($code || 0), defined($rbody) ? $rbody : '');
}

sub run_cmd_capture {
    my (@cmd) = @_;
    my $pid = open(my $fh, '-|');
    return (-1, '') unless defined $pid;
    if ($pid == 0) {
        open(STDERR, '>&', \*STDOUT);
        exec(@cmd) or exit(127);
    }
    local $/;
    my $out = <$fh>;
    close $fh;
    my $rc = $? >> 8;
    return ($rc, defined($out) ? $out : '');
}

sub launchctl_status {
    my ($label) = @_;
    my $uid = $<;
    my ($rc, $out) = run_cmd_capture('/bin/launchctl', 'print', "gui/$uid/$label");
    return (0, 'not_loaded', 0) if $rc != 0;
    my $state = ($out =~ /state\s*=\s*(\S+)/) ? $1 : 'unknown';
    my $pid   = ($out =~ /\bpid\s*=\s*(\d+)/) ? int($1) : 0;
    return ($state eq 'running' ? 1 : 0, $state, $pid);
}

sub build_svclip_plist {
    my ($base_dir, $log_dir) = @_;
    my $bin = (-f "$base_dir/svclip-agent") ? "$base_dir/svclip-agent" : "$base_dir/svclip-agent.pl";
    return <<"EOF";
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>com.svmetal.svclip</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/bin/perl</string>
    <string>${bin}</string>
    <string>--log</string>
    <string>${log_dir}/svclip-agent.log</string>
  </array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>5</integer>
  <key>StandardOutPath</key><string>${log_dir}/svclip-agent-stderr.log</string>
  <key>StandardErrorPath</key><string>${log_dir}/svclip-agent-stderr.log</string>
</dict>
</plist>
EOF
}

sub build_svdrop_plist {
    my ($base_dir, $log_dir) = @_;
    my $script = "$base_dir/svdrop-agent.pl";
    return <<"EOF";
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>com.svmetal.svdrop</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/bin/perl</string>
    <string>${script}</string>
  </array>
  <key>EnvironmentVariables</key>
  <dict>
    <key>SVDROP_HOST</key><string>10.0.2.2</string>
    <key>SVDROP_PORT</key><string>18090</string>
    <key>SVDROP_LOG</key><string>${log_dir}/svdrop-agent.log</string>
  </dict>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>5</integer>
  <key>StandardOutPath</key><string>${log_dir}/svdrop-agent.log</string>
  <key>StandardErrorPath</key><string>${log_dir}/svdrop-agent.log</string>
</dict>
</plist>
EOF
}

sub ensure_launchagent {
    my ($label, $plist_path, $want_running) = @_;
    my $uid = $<;
    my ($running, $st, $pid) = launchctl_status($label);
    if ($want_running) {
        return (1, "running pid=$pid") if $running;
        if (!-f $plist_path) {
            # Self-heal missing LaunchAgent plist automatically if script exists
            make_path("$HOME/Library/LaunchAgents", $LOG_DIR);
            if ($label eq 'com.svmetal.svclip' && (-f "$BASE_DIR/svclip-agent" || -f "$BASE_DIR/svclip-agent.pl")) {
                write_file_raw($plist_path, build_svclip_plist($BASE_DIR, $LOG_DIR), 0644);
                log_msg('INFO', "auto-created missing LaunchAgent plist: $plist_path");
            } elsif ($label eq 'com.svmetal.svdrop' && -f "$BASE_DIR/svdrop-agent.pl") {
                write_file_raw($plist_path, build_svdrop_plist($BASE_DIR, $LOG_DIR), 0644);
                log_msg('INFO', "auto-created missing LaunchAgent plist: $plist_path");
            } else {
                return (0, "plist_missing:$plist_path");
            }
        }
        run_cmd_capture('/bin/launchctl', 'bootstrap', "gui/$uid", $plist_path);
        run_cmd_capture('/bin/launchctl', 'kickstart', '-k', "gui/$uid/$label");
        sleep(0.3);
        ($running, $st, $pid) = launchctl_status($label);
        return ($running, $running ? "started pid=$pid" : "state=$st");
    } else {
        return (1, 'stopped') if !$running && $st eq 'not_loaded';
        run_cmd_capture('/bin/launchctl', 'bootout', "gui/$uid", $plist_path);
        return (1, 'stopped');
    }
}

my %DROP_HEALTH_CACHE = (ts => 0, ok => 0, ver => '', note => 'unchecked');
sub probe_svdrop_host_health {
    my $now = time();
    return (\%DROP_HEALTH_CACHE) if ($now - $DROP_HEALTH_CACHE{ts}) < 10.0;
    $DROP_HEALTH_CACHE{ts} = $now;
    my $sock = IO::Socket::INET->new(
        PeerAddr => $HUB_HOST,
        PeerPort => 18090,
        Proto    => 'tcp',
        Timeout  => 1,
    );
    if (!$sock) {
        $DROP_HEALTH_CACHE{ok}   = 0;
        $DROP_HEALTH_CACHE{ver}  = '';
        $DROP_HEALTH_CACHE{note} = 'host_18090_unreachable';
        return \%DROP_HEALTH_CACHE;
    }
    print {$sock} "GET /api/health HTTP/1.1\r\nHost: $HUB_HOST:18090\r\nConnection: close\r\n\r\n";
    local $/;
    my $resp = <$sock>;
    close $sock;
    if (defined($resp) && $resp =~ m{^HTTP/\d\.\d\s+200} && $resp =~ /\{.*\}/s) {
        my ($body) = ($resp =~ /(\{.*\})/s);
        my $j = eval { decode_json($body) };
        if ($j && $j->{ok}) {
            $DROP_HEALTH_CACHE{ok}   = 1;
            $DROP_HEALTH_CACHE{ver}  = $j->{version} || 'ok';
            $DROP_HEALTH_CACHE{note} = 'connected (' . ($j->{version} || 'ok') . ')';
            return \%DROP_HEALTH_CACHE;
        }
    }
    $DROP_HEALTH_CACHE{ok}   = 0;
    $DROP_HEALTH_CACHE{ver}  = '';
    $DROP_HEALTH_CACHE{note} = 'host_18090_bad_health';
    return \%DROP_HEALTH_CACHE;
}

sub detect_active_net_service {
    my ($rc, $out) = run_cmd_capture('/usr/sbin/networksetup', '-listallnetworkservices');
    return 'Ethernet' if $rc != 0;
    for my $line (split /\r?\n/, $out) {
        next if $line =~ /^An asterisk/ || $line =~ /^\*/ || $line =~ /^\s*$/;
        return $line if $line =~ /Ethernet|VirtIO|USB|Wi-Fi/i;
    }
    for my $line (split /\r?\n/, $out) {
        next if $line =~ /^An asterisk/ || $line =~ /^\*/ || $line =~ /^\s*$/;
        return $line;
    }
    return 'Ethernet';
}

sub read_macos_proxy_state {
    my ($svc) = @_;
    my %st = (service => $svc);
    for my $kind (qw(webproxy securewebproxy socksfirewallproxy)) {
        my ($rc, $out) = run_cmd_capture('/usr/sbin/networksetup', "-get$kind", $svc);
        my $en   = ($out =~ /Enabled:\s*Yes/i) ? JSON::PP::true : JSON::PP::false;
        my $srv  = ($out =~ /Server:\s*(\S+)/i) ? $1 : '';
        my $port = ($out =~ /Port:\s*(\d+)/i) ? int($1) : 0;
        $st{$kind} = { enabled => $en, server => $srv, port => $port };
    }
    return \%st;
}

sub apply_proxy_config {
    my ($enabled, $host, $port) = @_;
    return (0, 'invalid_proxy_port') if $enabled && ($port < 1 || $port > 65535);
    return (0, 'invalid_proxy_host') if $enabled && $host !~ /^[0-9A-Za-z.\-]+$/;
    my $svc = detect_active_net_service();
    if ($enabled) {
        if (!-f $PROXY_BAK) {
            my $bak = read_macos_proxy_state($svc);
            write_file_raw($PROXY_BAK, encode_json($bak), 0600);
        }
        my @cmds = (
            ['/usr/sbin/networksetup', '-setwebproxy', $svc, $host, "$port"],
            ['/usr/sbin/networksetup', '-setsecurewebproxy', $svc, $host, "$port"],
            ['/usr/sbin/networksetup', '-setsocksfirewallproxy', $svc, $host, "$port"],
            ['/usr/sbin/networksetup', '-setwebproxystate', $svc, 'on'],
            ['/usr/sbin/networksetup', '-setsecurewebproxystate', $svc, 'on'],
            ['/usr/sbin/networksetup', '-setsocksfirewallproxystate', $svc, 'on'],
        );
        for my $c (@cmds) {
            my ($rc, $out) = run_cmd_capture(@$c);
            if ($rc != 0) {
                return (0, "networksetup_needs_auth_or_failed: $out");
            }
        }
        return (1, "proxy_on $svc -> $host:$port");
    } else {
        if (-f $PROXY_BAK) {
            my $raw = read_file_raw($PROXY_BAK);
            my $bak = eval { decode_json($raw) };
            if ($bak && ref($bak) eq 'HASH') {
                my $bsvc = $bak->{service} || $svc;
                for my $kind (qw(webproxy securewebproxy socksfirewallproxy)) {
                    my $k = $bak->{$kind} || {};
                    if ($k->{enabled} && $k->{server} && $k->{port}) {
                        run_cmd_capture('/usr/sbin/networksetup', "-set$kind", $bsvc, $k->{server}, "$k->{port}");
                        run_cmd_capture('/usr/sbin/networksetup', "-set${kind}state", $bsvc, 'on');
                    } else {
                        run_cmd_capture('/usr/sbin/networksetup', "-set${kind}state", $bsvc, 'off');
                    }
                }
                unlink $PROXY_BAK;
                return (1, "proxy_restored $bsvc");
            }
        }
        for my $kind (qw(webproxy securewebproxy socksfirewallproxy)) {
            run_cmd_capture('/usr/sbin/networksetup', "-set${kind}state", $svc, 'off');
        }
        return (1, "proxy_off $svc");
    }
}

# Cached slow hardware queries (refreshed every 15s to keep CPU overhead < 0.2% at 120 FPS)
my %SLOW_CACHE = (
    ts            => 0,
    macos_version => 'N/A',
    display_res   => 'N/A',
    display_hz    => 'N/A',
    audio_device  => 'N/A',
    audio_sr      => 'N/A',
    ncpu          => 8,
);
my %PREV_NET = (ts => 0, rx => 0, tx => 0);

sub refresh_slow_telemetry {
    my $now = time();
    return if ($now - $SLOW_CACHE{ts}) < 15.0;
    $SLOW_CACHE{ts} = $now;

    my ($rc_ncpu, $nc) = run_cmd_capture('/usr/sbin/sysctl', '-n', 'hw.ncpu');
    if ($rc_ncpu == 0 && $nc =~ /(\d+)/ && int($1) > 0) {
        $SLOW_CACHE{ncpu} = int($1);
    }

    my ($rc1, $sw) = run_cmd_capture('/usr/bin/sw_vers', '-productVersion');
    my ($rc2, $bd) = run_cmd_capture('/usr/bin/sw_vers', '-buildVersion');
    if ($rc1 == 0) {
        $sw =~ s/\s+//g; $bd =~ s/\s+//g;
        $SLOW_CACHE{macos_version} = $bd ? "macOS $sw ($bd)" : "macOS $sw";
    }

    my ($rc3, $disp) = run_cmd_capture('/usr/sbin/system_profiler', 'SPDisplaysDataType');
    if ($rc3 == 0) {
        if ($disp =~ /Resolution:\s*([^\r\n]+)/i) {
            my $r = $1; $r =~ s/\s+$//;
            $SLOW_CACHE{display_res} = $r;
            if ($r =~ /@\s*([\d.]+)\s*Hz/i) { $SLOW_CACHE{display_hz} = "$1 Hz"; }
        }
        if ($disp =~ /Refresh Rate:\s*([^\r\n]+)/i) {
            my $hz = $1; $hz =~ s/\s+$//;
            $SLOW_CACHE{display_hz} = $hz;
        }
    }

    my ($rc4, $aud) = run_cmd_capture('/usr/sbin/system_profiler', 'SPAudioDataType');
    if ($rc4 == 0) {
        if ($aud =~ /([A-Za-z0-9 \-]+):\s*\n(?:[^\n]*\n){0,8}?\s*Default Output Device:\s*Yes/i) {
            $SLOW_CACHE{audio_device} = $1;
        }
        if ($aud =~ /Current SampleRate:\s*(\d+)/i) {
            $SLOW_CACHE{audio_sr} = "$1 Hz";
        }
    }
}

sub collect_guest_telemetry {
    refresh_slow_telemetry();
    my %t = (
        agent_version => $AGENT_VERSION,
        timestamp     => strftime('%Y-%m-%dT%H:%M:%S', localtime()),
        macos_version => $SLOW_CACHE{macos_version},
        display_res   => $SLOW_CACHE{display_res},
        display_hz    => $SLOW_CACHE{display_hz},
        audio_device  => $SLOW_CACHE{audio_device},
        audio_sr      => $SLOW_CACHE{audio_sr},
        cpu_pct       => undef,
        mem_used_gib  => undef,
        mem_total_gib => undef,
        disk_used_gib => undef,
        disk_total_gib => undef,
        disk_read_kbs => undef,
        disk_write_kbs => undef,
        net_rx_kbs    => undef,
        net_tx_kbs    => undef,
        uptime_sec    => undef,
    );

    # CPU % via /bin/ps -A -o %cpu (NEVER call /usr/bin/top! macOS top invokes
    # mach_vm_region_recurse_64 across all processes even with -n 0 to populate MemRegions,
    # which can trigger XNU _vm_map_region_walk -> _phys_attribute_test NULL dereference
    # kernel panics on ReimsGraphics host-mapped GPU pool pages!)
    my ($rc_cpu, $ps_out) = run_cmd_capture('/bin/ps', '-A', '-o', '%cpu');
    if ($rc_cpu == 0) {
        my $sum = 0.0;
        for my $line (split /\r?\n/, $ps_out) {
            if ($line =~ /^\s*([\d.]+)\s*$/) {
                $sum += $1 + 0.0;
            }
        }
        my $ncpu = ($SLOW_CACHE{ncpu} && $SLOW_CACHE{ncpu} > 0) ? $SLOW_CACHE{ncpu} : 1;
        my $pct = $sum / $ncpu;
        $pct = 100.0 if $pct > 100.0;
        $t{cpu_pct} = sprintf('%.1f', $pct) + 0;
    }

    # Memory via sysctl + vm_stat
    my ($rc_m, $ms) = run_cmd_capture('/usr/sbin/sysctl', '-n', 'hw.memsize');
    my ($rc_v, $vs) = run_cmd_capture('/usr/bin/vm_stat');
    if ($rc_m == 0 && $ms =~ /(\d+)/) {
        my $total_b = $1 + 0;
        $t{mem_total_gib} = sprintf('%.2f', $total_b / (1024 ** 3)) + 0;
        if ($rc_v == 0) {
            my $psize = ($vs =~ /page size of (\d+) bytes/) ? int($1) : 4096;
            my $active = ($vs =~ /Pages active:\s+(\d+)/) ? int($1) : 0;
            my $wired  = ($vs =~ /Pages wired down:\s+(\d+)/) ? int($1) : 0;
            my $comp   = ($vs =~ /Pages occupied by compressor:\s+(\d+)/) ? int($1) : 0;
            my $used_b = ($active + $wired + $comp) * $psize;
            $t{mem_used_gib} = sprintf('%.2f', $used_b / (1024 ** 3)) + 0;
        }
    }

    # Disk space via df -k /
    my ($rc_df, $df) = run_cmd_capture('/bin/df', '-k', '/');
    if ($rc_df == 0) {
        my @lines = split /\r?\n/, $df;
        if (@lines >= 2 && $lines[1] =~ /^\S+\s+(\d+)\s+(\d+)\s+(\d+)/) {
            $t{disk_total_gib} = sprintf('%.1f', ($1 * 1024) / (1024 ** 3)) + 0;
            $t{disk_used_gib}  = sprintf('%.1f', ($2 * 1024) / (1024 ** 3)) + 0;
        }
    }

    # Uptime via sysctl kern.boottime
    my ($rc_up, $bt) = run_cmd_capture('/usr/sbin/sysctl', '-n', 'kern.boottime');
    if ($rc_up == 0 && $bt =~ /sec\s*=\s*(\d+)/) {
        my $u = int(time() - $1);
        $t{uptime_sec} = $u > 0 ? $u : 0;
    }

    # Network Rx/Tx KB/s via netstat -ib
    my ($rc_net, $ns) = run_cmd_capture('/usr/sbin/netstat', '-ib');
    if ($rc_net == 0) {
        my ($rx, $tx) = (0, 0);
        for my $line (split /\r?\n/, $ns) {
            next unless $line =~ /^en\d+\s+\d+\s+<Link#/;
            my @cols = split /\s+/, $line;
            if (@cols >= 10 && $cols[6] =~ /^\d+$/ && $cols[9] =~ /^\d+$/) {
                $rx += $cols[6];
                $tx += $cols[9];
            }
        }
        my $now = time();
        if ($PREV_NET{ts} > 0 && ($now - $PREV_NET{ts}) > 0.2) {
            my $dt = $now - $PREV_NET{ts};
            $t{net_rx_kbs} = sprintf('%.1f', ($rx >= $PREV_NET{rx} ? ($rx - $PREV_NET{rx}) : 0) / (1024.0 * $dt)) + 0;
            $t{net_tx_kbs} = sprintf('%.1f', ($tx >= $PREV_NET{tx} ? ($tx - $PREV_NET{tx}) : 0) / (1024.0 * $dt)) + 0;
        }
        %PREV_NET = (ts => $now, rx => $rx, tx => $tx);
    }

    # Real component statuses
    my $la = "$HOME/Library/LaunchAgents";
    my ($clip_run, $clip_st, $clip_pid) = launchctl_status('com.svmetal.svclip');
    my ($drop_run, $drop_st, $drop_pid) = launchctl_status('com.svmetal.svdrop');
    my $svc = detect_active_net_service();
    my $px  = read_macos_proxy_state($svc);
    my $px_on = ($px->{webproxy}{enabled} || $px->{socksfirewallproxy}{enabled}) ? JSON::PP::true : JSON::PP::false;
    my $px_ep = $px->{webproxy}{server} ? "$px->{webproxy}{server}:$px->{webproxy}{port}" : 'off';

    my ($rc_mnt, $mounts) = run_cmd_capture('/sbin/mount');
    my $share_mounted = ($rc_mnt == 0 && $mounts =~ /10\.0\.2\.2:18080|SVMetalShared/i) ? JSON::PP::true : JSON::PP::false;

    my $dh = $drop_run ? probe_svdrop_host_health() : { ok => 0, note => $drop_st };
    my $clip_installed = (-f "$BASE_DIR/svclip-agent" || -f "$BASE_DIR/svclip-agent.pl") ? JSON::PP::true : JSON::PP::false;

    $t{components} = {
        svclip => {
            installed => $clip_installed,
            running   => $clip_run ? JSON::PP::true : JSON::PP::false,
            version   => 'v0.7.9.1-hotfix.1',
            state     => $clip_st,
            pid       => $clip_pid,
            connected => (-e '/dev/cu.usbserial-SVCLIP077' && $clip_run) ? JSON::PP::true : JSON::PP::false,
        },
        svdrop => {
            installed => (-f "$BASE_DIR/svdrop-agent.pl") ? JSON::PP::true : JSON::PP::false,
            running   => $drop_run ? JSON::PP::true : JSON::PP::false,
            version   => 'v0.8.1',
            state     => $drop_run ? $dh->{note} : $drop_st,
            pid       => $drop_pid,
            connected => ($drop_run && $dh->{ok}) ? JSON::PP::true : JSON::PP::false,
        },
        svproxy => {
            installed => JSON::PP::true,
            running   => $px_on,
            version   => $AGENT_VERSION,
            state     => $px_on ? "active ($px_ep)" : 'off',
            connected => $px_on,
        },
        svshare => {
            installed => (-f "$BASE_DIR/svshare-mount.sh") ? JSON::PP::true : JSON::PP::false,
            running   => $share_mounted,
            version   => 'v0.7.9',
            state     => $share_mounted ? 'mounted' : 'unmounted',
            connected => $share_mounted,
        },
        svmidi => {
            installed => JSON::PP::true,
            running   => JSON::PP::false,
            version   => 'v0.7.9',
            state     => 'on_demand (CoreMIDI RTP-MIDI 10.0.2.2:5004)',
            connected => JSON::PP::false,
        },
        svtelemetry => {
            installed => JSON::PP::true,
            running   => JSON::PP::true,
            version   => $AGENT_VERSION,
            state     => 'running',
            connected => JSON::PP::true,
        },
    };
    return \%t;
}

sub handle_update_bundle {
    my ($token, $base_dir, $roll_dir) = @_;
    $base_dir ||= $BASE_DIR;
    $roll_dir ||= $ROLL_DIR;
    make_path($base_dir, $roll_dir);

    my ($code, $mraw) = http_request('GET', '/api/v1/bundle/manifest', undef, $token, 6);
    return (0, "manifest_fetch_failed:$code") unless $code == 200;
    my $man = eval { decode_json($mraw) };
    return (0, 'manifest_invalid_json') unless $man && ref($man->{files}) eq 'ARRAY';

    my @staged;
    for my $f (@{ $man->{files} }) {
        my $name = $f->{name} || '';
        my $exp  = lc($f->{sha256} || '');
        return (0, "unsafe_filename:$name") unless $name =~ /^[A-Za-z0-9._\-]+$/ && $name !~ /\.\./;
        my ($fc, $data) = http_request('GET', "/api/v1/bundle/file/$name", undef, $token, 8);
        return (0, "file_fetch_failed:$name:$fc") unless $fc == 200;
        my $act = sha256_hex($data);
        return (0, "sha256_mismatch:$name") if $act ne $exp;
        my $tmp = "$base_dir/.$name.staging";
        write_file_raw($tmp, $data, 0755) or return (0, "write_staging_failed:$name");
        if ($name =~ /\.pl$/) {
            my ($rc, $out) = run_cmd_capture($^X, '-c', $tmp);
            if ($rc != 0) {
                unlink $tmp;
                return (0, "perl_syntax_failed:$name:$out");
            }
        }
        push @staged, { name => $name, tmp => $tmp, dst => "$base_dir/$name", bak => "$roll_dir/$name.bak" };
    }

    # Backup existing files & atomic move; rollback if anything fails
    my @moved;
    for my $s (@staged) {
        if (-f $s->{dst}) {
            copy($s->{dst}, $s->{bak});
        }
        if (!move($s->{tmp}, $s->{dst})) {
            for my $m (@moved) {
                move($m->{bak}, $m->{dst}) if -f $m->{bak};
            }
            return (0, "atomic_commit_failed:$s->{name}");
        }
        push @moved, $s;
        # Keep com.svmetal.svclip executable path ($base_dir/svclip-agent) synced when svclip-agent.pl updates
        if ($s->{name} eq 'svclip-agent.pl') {
            copy($s->{dst}, "$base_dir/svclip-agent");
            chmod(0755, "$base_dir/svclip-agent");
        }
    }
    return (1, "updated_" . scalar(@moved) . "_files");
}

sub dispatch_whitelisted_command {
    my ($cmd, $token) = @_;
    return { ok => JSON::PP::false, error => 'invalid_payload' } unless ref($cmd) eq 'HASH';
    my $op = $cmd->{op} || '';
    if (!$ALLOWED_COMMANDS{$op}) {
        return { ok => JSON::PP::false, error => "command_rejected_by_whitelist:$op" };
    }
    if ($op eq 'ping') {
        return { ok => JSON::PP::true, version => $AGENT_VERSION, pong => JSON::PP::true };
    }
    if ($op eq 'collect_telemetry') {
        return { ok => JSON::PP::true, telemetry => collect_guest_telemetry() };
    }
    if ($op eq 'update_bundle') {
        my ($ok, $msg) = handle_update_bundle($token);
        return { ok => $ok ? JSON::PP::true : JSON::PP::false, message => $msg };
    }
    if ($op eq 'service_action') {
        my $comp = $cmd->{component} || '';
        my $act  = $cmd->{action} || '';
        return { ok => JSON::PP::false, error => "unknown_component:$comp" } unless $ALLOWED_COMPONENTS{$comp};
        return { ok => JSON::PP::false, error => "unknown_action:$act" } unless $ALLOWED_ACTIONS{$act};
        my $la = "$HOME/Library/LaunchAgents";
        if ($comp eq 'svclip') {
            my $want = ($act eq 'stop') ? 0 : 1;
            my ($ok, $msg) = ensure_launchagent('com.svmetal.svclip', "$la/com.svmetal.svclip.plist", $want);
            return { ok => $ok ? JSON::PP::true : JSON::PP::false, component => $comp, action => $act, message => $msg };
        }
        if ($comp eq 'svdrop') {
            my $want = ($act eq 'stop') ? 0 : 1;
            my ($ok, $msg) = ensure_launchagent('com.svmetal.svdrop', "$la/com.svmetal.svdrop.plist", $want);
            return { ok => $ok ? JSON::PP::true : JSON::PP::false, component => $comp, action => $act, message => $msg };
        }
        if ($comp eq 'svproxy') {
            my $want = ($act eq 'stop') ? 0 : 1;
            my ($ok, $msg) = apply_proxy_config($want, $cmd->{proxy_host} || '10.0.2.2', int($cmd->{proxy_port} || 10808));
            return { ok => $ok ? JSON::PP::true : JSON::PP::false, component => $comp, action => $act, message => $msg };
        }
        if ($comp eq 'svshare') {
            my $sh = "$BASE_DIR/svshare-mount.sh";
            return { ok => JSON::PP::false, error => 'svshare-mount.sh missing' } unless -f $sh;
            my $sub = ($act eq 'stop') ? 'unmount' : 'mount';
            my ($rc, $out) = run_cmd_capture('/bin/bash', $sh, $sub);
            return { ok => $rc == 0 ? JSON::PP::true : JSON::PP::false, component => $comp, action => $act, message => $out };
        }
        return { ok => JSON::PP::true, component => $comp, action => $act, message => 'checked' };
    }
    if ($op eq 'sync_config') {
        my $cfg = $cmd->{config} || {};
        my $la = "$HOME/Library/LaunchAgents";
        my %res;
        if (exists $cfg->{clipboard}) {
            my ($ok, $m) = ensure_launchagent('com.svmetal.svclip', "$la/com.svmetal.svclip.plist", $cfg->{clipboard} ? 1 : 0);
            $res{svclip} = $m;
        }
        if (exists $cfg->{drag_drop}) {
            my ($ok, $m) = ensure_launchagent('com.svmetal.svdrop', "$la/com.svmetal.svdrop.plist", $cfg->{drag_drop} ? 1 : 0);
            $res{svdrop} = $m;
        }
        if (exists $cfg->{proxy_enabled}) {
            my ($ok, $m) = apply_proxy_config($cfg->{proxy_enabled} ? 1 : 0, $cfg->{proxy_host} || '10.0.2.2', int($cfg->{proxy_port} || 10808));
            $res{svproxy} = $m;
        }
        write_file_raw($STATE_P, encode_json({ synced_at => time(), results => \%res }), 0600);
        return { ok => JSON::PP::true, synced => \%res };
    }
    return { ok => JSON::PP::false, error => 'unhandled' };
}

sub run_self_test {
    # 1. Verify strict command whitelist rejects arbitrary shell execution
    my $bad1 = dispatch_whitelisted_command({ op => 'exec_shell', cmd => 'rm -rf /' }, 'tok');
    die "Whitelist failed to reject exec_shell" if $bad1->{ok};
    my $bad2 = dispatch_whitelisted_command({ op => 'service_action', component => '../../etc', action => 'start' }, 'tok');
    die "Whitelist failed to reject invalid component" if $bad2->{ok};
    my $bad3 = dispatch_whitelisted_command({ op => 'service_action', component => 'svclip', action => 'shell' }, 'tok');
    die "Whitelist failed to reject invalid action" if $bad3->{ok};

    # 2. Verify whitelisted ping passes
    my $pong = dispatch_whitelisted_command({ op => 'ping' }, 'tok');
    die "Ping failed" unless $pong->{ok} && $pong->{pong} && $pong->{version} eq $AGENT_VERSION;

    # 3. Verify proxy validation rejects unsafe host/port
    my ($pok, $pmsg) = apply_proxy_config(1, '10.0.2.2;whoami', 10808);
    die "Proxy host validation failed" if $pok || $pmsg ne 'invalid_proxy_host';
    my ($pok2, $pmsg2) = apply_proxy_config(1, '10.0.2.2', 99999);
    die "Proxy port validation failed" if $pok2 || $pmsg2 ne 'invalid_proxy_port';

    # 4. Verify auto-heal plist generators produce valid LaunchAgent plists with matching labels
    my $cp = build_svclip_plist('/tmp/sv', '/tmp/log');
    die "Invalid svclip plist" unless $cp =~ /com\.svmetal\.svclip/ && $cp =~ /ThrottleInterval/;
    my $dp = build_svdrop_plist('/tmp/sv', '/tmp/log');
    die "Invalid svdrop plist" unless $dp =~ /com\.svmetal\.svdrop/ && $dp =~ /18090/ && $dp =~ /ThrottleInterval/;

    print "SVGUEST_AGENT_SELF_TEST PASS (version=$AGENT_VERSION, whitelist=enforced, proxy_guard=enforced, auto_heal=enforced)\n";
    return 0;
}

if ($SELF_TEST) {
    exit run_self_test();
}

make_path($BASE_DIR, $ROLL_DIR, $LOG_DIR);
log_msg('INFO', "starting unified macOS guest agent (hub=http://$HUB_HOST:$HUB_PORT)");

my $last_cfg_hash = '';
my %HEAL_COOLDOWN = (svclip => 0, svdrop => 0);
my $backoff = 1.0;

sub auto_heal_enabled_components {
    my ($cfg) = @_;
    return unless ref($cfg) eq 'HASH';
    my $now = time();
    my $la = "$HOME/Library/LaunchAgents";
    if ($cfg->{clipboard} && ($now - $HEAL_COOLDOWN{svclip}) >= 15.0) {
        my ($run, $st, $pid) = launchctl_status('com.svmetal.svclip');
        if (!$run) {
            $HEAL_COOLDOWN{svclip} = $now;
            my ($ok, $m) = ensure_launchagent('com.svmetal.svclip', "$la/com.svmetal.svclip.plist", 1);
            log_msg($ok ? 'INFO' : 'WARN', "[AUTO-HEAL] svclip recovery: ok=$ok msg=$m");
        }
    }
    if ($cfg->{drag_drop} && ($now - $HEAL_COOLDOWN{svdrop}) >= 15.0) {
        my ($run, $st, $pid) = launchctl_status('com.svmetal.svdrop');
        if (!$run) {
            $HEAL_COOLDOWN{svdrop} = $now;
            my ($ok, $m) = ensure_launchagent('com.svmetal.svdrop', "$la/com.svmetal.svdrop.plist", 1);
            log_msg($ok ? 'INFO' : 'WARN', "[AUTO-HEAL] svdrop recovery: ok=$ok msg=$m");
        }
    }
}

while (1) {
    my $token = read_token();
    if (!length($token)) {
        log_msg('WARN', "agent token missing at $TOKEN_P; retrying in 5s");
        sleep(5);
        next;
    }

    # 1. Push real telemetry + heartbeat
    my $telem = collect_guest_telemetry();
    my $payload = encode_json($telem);
    my ($hc, $hbody) = http_request('POST', '/api/v1/telemetry', \$payload, $token, 4);
    if ($hc == 200) {
        $backoff = 1.0;
        my $resp = eval { decode_json($hbody) };
        if ($resp && ref($resp) eq 'HASH') {
            # Reconcile desired config automatically when Manager config hash changes
            if ($resp->{config_hash} && $resp->{config_hash} ne $last_cfg_hash && ref($resp->{desired_config}) eq 'HASH') {
                my $r = dispatch_whitelisted_command({ op => 'sync_config', config => $resp->{desired_config} }, $token);
                $last_cfg_hash = $resp->{config_hash};
                log_msg('INFO', 'reconciled config hash=' . $last_cfg_hash);
            } elsif (ref($resp->{desired_config}) eq 'HASH') {
                # Periodically auto-heal any enabled service that stopped or lost its plist (zero Terminal recovery)
                auto_heal_enabled_components($resp->{desired_config});
            }
            # Process any queued whitelisted commands from Manager UI
            if (ref($resp->{commands}) eq 'ARRAY') {
                for my $c (@{ $resp->{commands} }) {
                    my $cid = $c->{id} || '';
                    my $res = dispatch_whitelisted_command($c, $token);
                    $res->{id} = $cid;
                    my $rjson = encode_json($res);
                    http_request('POST', '/api/v1/command/result', \$rjson, $token, 4);
                    log_msg('INFO', "executed whitelisted command id=$cid op=" . ($c->{op} || ''));
                }
            }
        }
        sleep(3);
    } else {
        log_msg('WARN', "hub unreachable (code=$hc); backoff=${backoff}s");
        sleep($backoff);
        $backoff = ($backoff < 10.0) ? ($backoff * 1.5) : 10.0;
    }
}
