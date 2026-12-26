use std::collections::{HashMap, HashSet};
use std::fs::{self, File};
use std::io::{BufWriter, Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream, ToSocketAddrs};
use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::{mpsc, Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

#[derive(Clone, Debug)]
pub struct ScanMethod {
    pub id: String,
    pub name_fa: String,
    pub name_en: String,
    pub ports: String,
    pub desc_fa: String,
    pub desc_en: String,
}

impl ScanMethod {
    pub fn port_count(&self) -> usize {
        expand_ports_dedup(&self.ports).len()
    }
}

pub fn default_methods() -> Vec<ScanMethod> {
    vec![
        ScanMethod {
            id: "method-1".to_string(),
            name_fa: "متود ۱ - تک پورت SSH (22)".to_string(),
            name_en: "Method 1 - Single SSH Port (22)".to_string(),
            ports: "22".to_string(),
            desc_fa: "اسکن سریع پورت ۲۲ (SSH)".to_string(),
            desc_en: "Quick scan for SSH port 22".to_string(),
        },
        ScanMethod {
            id: "method-2".to_string(),
            name_fa: "متود ۲ - پورت‌های وب و SSH (22 443 80)".to_string(),
            name_en: "Method 2 - Web & SSH Ports (22 443 80)".to_string(),
            ports: "22 443 80".to_string(),
            desc_fa: "پورت‌های کلیدی 22، 443 و 80".to_string(),
            desc_en: "Core ports 22, 443, and 80".to_string(),
        },
        ScanMethod {
            id: "method-3".to_string(),
            name_fa: "متود ۳ - رنج پورت ۱ تا ۱۰۰۰".to_string(),
            name_en: "Method 3 - Port Range 1-1000".to_string(),
            ports: "1-1000".to_string(),
            desc_fa: "اسکن کامل پورت‌های استاندارد ۱ تا ۱۰۰۰".to_string(),
            desc_en: "Full scan of standard ports 1 to 1000".to_string(),
        },
        ScanMethod {
            id: "method-4".to_string(),
            name_fa: "متود ۴ - پورت‌های رایج پراکسی (HTTP/SOCKS)".to_string(),
            name_en: "Method 4 - Common Proxy Ports (HTTP/SOCKS)".to_string(),
            ports: "80 81 443 1080 1081 10808 10809 2080 3128 7890 8000 8080 8081 8118 8443 8888 9050 9150".to_string(),
            desc_fa: "پرتکرارترین پورت‌های پراکسی HTTP، SOCKS4 و SOCKS5".to_string(),
            desc_en: "Most frequent HTTP, SOCKS4, and SOCKS5 proxy ports".to_string(),
        },
    ]
}

const METHODS_TXT_FILE: &str = "methods_rust.cfg";

pub fn load_methods() -> Vec<ScanMethod> {
    let path = Path::new(METHODS_TXT_FILE);
    if !path.exists() {
        let defs = default_methods();
        save_methods(&defs);
        return defs;
    }
    if let Ok(content) = fs::read_to_string(path) {
        let mut list = Vec::new();
        for line in content.lines() {
            let trimmed = line.trim();
            if trimmed.is_empty() || trimmed.starts_with('#') {
                continue;
            }
            let parts: Vec<&str> = trimmed.splitn(6, '|').collect();
            if parts.len() >= 4 {
                if parts[0] == "method-demo" {
                    continue;
                }
                list.push(ScanMethod {
                    id: parts[0].to_string(),
                    name_fa: parts[1].to_string(),
                    name_en: parts[2].to_string(),
                    ports: parts[3].to_string(),
                    desc_fa: parts.get(4).copied().unwrap_or("").to_string(),
                    desc_en: parts.get(5).copied().unwrap_or("").to_string(),
                });
            }
        }
        if !list.is_empty() {
            return list;
        }
    }
    let defs = default_methods();
    save_methods(&defs);
    defs
}

pub fn save_methods(methods: &[ScanMethod]) {
    if let Ok(file) = File::create(METHODS_TXT_FILE) {
        let mut w = BufWriter::new(file);
        for m in methods {
            let _ = writeln!(
                w,
                "{}|{}|{}|{}|{}|{}",
                m.id.replace('|', " "),
                m.name_fa.replace('|', " "),
                m.name_en.replace('|', " "),
                m.ports.replace('|', " "),
                m.desc_fa.replace('|', " "),
                m.desc_en.replace('|', " ")
            );
        }
    }
}

// ============================================================================
// PORT & IP RANGE PARSERS (LAZY O(1) MEMORY)
// ============================================================================
pub fn expand_ports_dedup(spec: &str) -> Vec<u16> {
    let mut ports = Vec::new();
    let mut seen = vec![false; 65536];

    let normalized = spec
        .replace([',', ';', '\n', '\r', '\t'], " ")
        .replace(" - ", "-")
        .replace(" -", "-")
        .replace("- ", "-");

    for token in normalized.split_whitespace() {
        if token.is_empty() {
            continue;
        }
        if let Some((left, right)) = token.split_once('-') {
            if let (Ok(mut s), Ok(mut e)) = (left.parse::<u32>(), right.parse::<u32>()) {
                if s > e {
                    std::mem::swap(&mut s, &mut e);
                }
                s = s.max(1);
                e = e.min(65535);
                for p in s..=e {
                    let pu = p as usize;
                    if !seen[pu] {
                        seen[pu] = true;
                        ports.push(p as u16);
                    }
                }
            }
        } else if let Ok(p) = token.parse::<u32>() {
            if (1..=65535).contains(&p) {
                let pu = p as usize;
                if !seen[pu] {
                    seen[pu] = true;
                    ports.push(p as u16);
                }
            }
        }
    }
    ports
}

#[derive(Clone, Debug)]
pub struct TargetRule {
    pub target_input: String,
    pub ports_spec: String,
    pub method_label: String,
}

#[derive(Clone, Debug)]
enum ParsedTargetLine {
    ExplicitIpPort(Ipv4Addr, u16),
    IpRange(u32, u32),
}

fn parse_target_line(raw: &str) -> Option<ParsedTargetLine> {
    let mut s = raw.trim();
    if s.is_empty() || s.starts_with('#') {
        return None;
    }
    if let Some((_, rest)) = s.split_once("://") {
        s = rest.trim_end_matches('/');
    }

    // 1. Explicit IP:Port (when no '/' or '-')
    if s.contains(':') && !s.contains('/') && !s.contains('-') {
        if let Some((host_p, port_p)) = s.rsplit_once(':') {
            if let Ok(port) = port_p.trim().parse::<u16>() {
                if port >= 1 {
                    if let Ok(ip) = host_p.trim().parse::<Ipv4Addr>() {
                        return Some(ParsedTargetLine::ExplicitIpPort(ip, port));
                    } else if let Ok(mut addrs) = (host_p.trim(), port).to_socket_addrs() {
                        if let Some(SocketAddr::V4(v4)) = addrs.find(|a| a.is_ipv4()) {
                            return Some(ParsedTargetLine::ExplicitIpPort(*v4.ip(), port));
                        }
                    }
                }
            }
        }
    }

    // 2. CIDR e.g. 192.168.1.0/24
    if let Some((ip_part, prefix_part)) = s.split_once('/') {
        if let (Ok(ip), Ok(prefix)) = (ip_part.trim().parse::<Ipv4Addr>(), prefix_part.trim().parse::<u32>()) {
            if prefix <= 32 {
                let ip_u32 = u32::from(ip);
                let mask = if prefix == 0 { 0 } else { !0u32 << (32 - prefix) };
                let net_start = ip_u32 & mask;
                let net_end = net_start | !mask;
                if prefix <= 30 && net_end > net_start + 1 {
                    return Some(ParsedTargetLine::IpRange(net_start + 1, net_end - 1));
                } else {
                    return Some(ParsedTargetLine::IpRange(net_start, net_end));
                }
            }
        }
    }

    // 3. Start-End IPv4 range e.g. 192.168.1.1-192.168.1.50 or 192.168.1.1-50
    if let Some((left, right)) = s.split_once('-') {
        let l = left.trim();
        let r = right.trim();
        if let Ok(start_ip) = l.parse::<Ipv4Addr>() {
            let end_ip_opt = if !r.contains('.') {
                if let Ok(last_octet) = r.parse::<u8>() {
                    let octs = start_ip.octets();
                    Some(Ipv4Addr::new(octs[0], octs[1], octs[2], last_octet))
                } else {
                    None
                }
            } else {
                r.parse::<Ipv4Addr>().ok()
            };

            if let Some(end_ip) = end_ip_opt {
                let mut a = u32::from(start_ip);
                let mut b = u32::from(end_ip);
                if a > b {
                    std::mem::swap(&mut a, &mut b);
                }
                return Some(ParsedTargetLine::IpRange(a, b));
            }
        }
    }

    // 4. Single IPv4 or Hostname
    if let Ok(ip) = s.parse::<Ipv4Addr>() {
        let u = u32::from(ip);
        return Some(ParsedTargetLine::IpRange(u, u));
    }
    if let Ok(mut addrs) = (s, 80).to_socket_addrs() {
        if let Some(SocketAddr::V4(v4)) = addrs.find(|a| a.is_ipv4()) {
            let u = u32::from(*v4.ip());
            return Some(ParsedTargetLine::IpRange(u, u));
        }
    }
    None
}

pub fn count_total_targets(rules: &[TargetRule]) -> u64 {
    let mut total: u64 = 0;
    for rule in rules {
        let ports = expand_ports_dedup(&rule.ports_spec);
        let p_len = if ports.is_empty() { 5 } else { ports.len() as u64 };
        for raw_line in rule.target_input.split(['\n', '\r', ',', ';']) {
            if let Some(parsed) = parse_target_line(raw_line) {
                match parsed {
                    ParsedTargetLine::ExplicitIpPort(_, _) => total += 1,
                    ParsedTargetLine::IpRange(s, e) => {
                        let hosts = (e as u64).saturating_sub(s as u64) + 1;
                        total = total.saturating_add(hosts.saturating_mul(p_len));
                    }
                }
            }
        }
    }
    total
}

pub fn stream_targets<F>(rules: &[TargetRule], stop_flag: &AtomicBool, mut callback: F)
where
    F: FnMut(Ipv4Addr, u16, &str),
{
    for rule in rules {
        if stop_flag.load(Ordering::Relaxed) {
            return;
        }
        let mut ports = expand_ports_dedup(&rule.ports_spec);
        if ports.is_empty() {
            ports = vec![80, 443, 1080, 3128, 8080];
        }
        for raw_line in rule.target_input.split(['\n', '\r', ',', ';']) {
            if stop_flag.load(Ordering::Relaxed) {
                return;
            }
            if let Some(parsed) = parse_target_line(raw_line) {
                match parsed {
                    ParsedTargetLine::ExplicitIpPort(ip, p) => {
                        callback(ip, p, "IP:Port");
                    }
                    ParsedTargetLine::IpRange(s, e) => {
                        for ip_u32 in s..=e {
                            if stop_flag.load(Ordering::Relaxed) {
                                return;
                            }
                            let ip = Ipv4Addr::from(ip_u32);
                            for &p in &ports {
                                if stop_flag.load(Ordering::Relaxed) {
                                    return;
                                }
                                callback(ip, p, &rule.method_label);
                            }
                        }
                    }
                }
            }
        }
    }
}

// ============================================================================
// STAGE 1: HIGH-SPEED TCP PORT SCAN + BANNER PROBE
// ============================================================================
#[derive(Clone, Debug)]
pub struct OpenPortRecord {
    pub ip: Ipv4Addr,
    pub port: u16,
    pub tcp_ms: u32,
    pub service: String,
    pub banner: String,
    pub method: String,
}

impl OpenPortRecord {
    pub fn target_str(&self) -> String {
        format!("{}:{}", self.ip, self.port)
    }
}

pub fn guess_service_name(port: u16, banner: &str) -> &'static str {
    let b_up = banner.to_ascii_uppercase();
    if b_up.starts_with("SSH-") {
        return "SSH";
    }
    if b_up.starts_with("HTTP/") {
        return "HTTP";
    }
    match port {
        21 => "FTP",
        22 => "SSH",
        23 => "Telnet",
        25 => "SMTP",
        53 => "DNS",
        80 | 81 | 8000 => "HTTP",
        443 | 8443 => "HTTPS",
        445 => "SMB",
        1080 | 1081 | 9050 | 9150 | 10808 => "SOCKS",
        2080 | 3128 | 7890 | 8080 | 8081 | 8118 | 8888 | 10809 => "HTTP-Proxy",
        3306 => "MySQL",
        3389 => "RDP",
        5432 => "PostgreSQL",
        6379 => "Redis",
        _ => "TCP/Open",
    }
}

pub fn scan_tcp_port(ip: Ipv4Addr, port: u16, timeout_ms: u64, method: &str) -> Option<OpenPortRecord> {
    let addr = SocketAddr::V4(SocketAddrV4::new(ip, port));
    let t0 = Instant::now();
    let stream = TcpStream::connect_timeout(&addr, Duration::from_millis(timeout_ms)).ok()?;
    let tcp_ms = t0.elapsed().as_millis() as u32;

    let _ = stream.set_read_timeout(Some(Duration::from_millis(90)));
    let mut buf = [0u8; 72];
    let mut banner = String::new();
    let mut stream_ref = &stream;
    if let Ok(n) = stream_ref.read(&mut buf) {
        if n > 0 {
            let s = String::from_utf8_lossy(&buf[..n]);
            banner = s
                .chars()
                .map(|c| if c == '\r' || c == '\n' || c == '\t' { ' ' } else { c })
                .collect::<String>()
                .trim()
                .chars()
                .take(48)
                .collect();
        }
    }

    let service = guess_service_name(port, &banner).to_string();
    Some(OpenPortRecord {
        ip,
        port,
        tcp_ms,
        service,
        banner,
        method: method.to_string(),
    })
}

// ============================================================================
// STAGE 2: PURE RUST RAW-SOCKET PROXY & INTERNET VERIFIER (HTTP / SOCKS5 / SOCKS4)
// ============================================================================
#[derive(Clone, Debug)]
pub struct ProxyRecord {
    pub ip: Ipv4Addr,
    pub port: u16,
    pub proto: String,
    pub exit_ip: String,
    pub avg_ms: u32,
    pub tcp_ms: u32,
    pub online: bool,
    pub checks_total: u32,
    pub checks_up: u32,
    pub checks_down: u32,
    pub flaps: u32,
    pub method: String,
}

impl ProxyRecord {
    pub fn proxy_str(&self) -> String {
        format!("{}:{}", self.ip, self.port)
    }

    pub fn uptime_pct(&self) -> u32 {
        if self.checks_total == 0 {
            100
        } else {
            ((self.checks_up as u64 * 100) / (self.checks_total as u64)) as u32
        }
    }

    pub fn is_flapping(&self) -> bool {
        self.checks_down > 0
    }
}

/// Upper bound for a single HTTP response we are willing to buffer.
const MAX_HTTP_BYTES: usize = 8 * 1024;

/// Finds the end of the header block (position just after CRLFCRLF).
fn find_header_end(buf: &[u8]) -> Option<usize> {
    buf.windows(4).position(|w| w == b"\r\n\r\n").map(|p| p + 4)
}

/// Extracts a Content-Length value from a header block, if present and valid.
fn header_content_length(head: &[u8]) -> Option<usize> {
    let text = String::from_utf8_lossy(head);
    for line in text.split("\r\n").skip(1) {
        if let Some((name, value)) = line.split_once(':') {
            if name.trim().eq_ignore_ascii_case("content-length") {
                return value.trim().parse::<usize>().ok();
            }
        }
    }
    None
}

/// Reads an HTTP response incrementally until the headers are complete and the
/// declared body has arrived (or the byte/time budget is exhausted).
///
/// Returns `None` when no complete header block could be read. Partial bodies
/// are returned as-is so a caller can still decide that the exchange failed.
fn read_http_response(
    stream: &mut TcpStream,
    deadline: Instant,
    max_bytes: usize,
) -> Option<Vec<u8>> {
    let mut buf: Vec<u8> = Vec::with_capacity(1024);
    let mut chunk = [0u8; 512];
    let mut header_end: Option<usize> = None;
    let mut expected: Option<usize> = None;

    loop {
        if Instant::now() >= deadline || buf.len() >= max_bytes {
            break;
        }
        let want = (max_bytes - buf.len()).min(chunk.len());
        match stream.read(&mut chunk[..want]) {
            Ok(0) => break,
            Ok(n) => {
                buf.extend_from_slice(&chunk[..n]);
                if header_end.is_none() {
                    if let Some(end) = find_header_end(&buf) {
                        header_end = Some(end);
                        expected = header_content_length(&buf[..end]);
                    }
                }
                if let (Some(end), Some(len)) = (header_end, expected) {
                    if buf.len() >= end.saturating_add(len.min(max_bytes)) {
                        break;
                    }
                }
            }
            Err(_) => break,
        }
    }

    if header_end.is_none() {
        return None;
    }
    if buf.len() > max_bytes {
        buf.truncate(max_bytes);
    }
    Some(buf)
}

fn parse_http_status_and_ip(raw: &[u8]) -> Option<(u16, String)> {
    let text = String::from_utf8_lossy(raw);
    let (head, body) = text.split_once("\r\n\r\n")?;
    let first_line = head.lines().next()?;
    let mut parts = first_line.split_whitespace();
    let _http_ver = parts.next()?;
    let status: u16 = parts.next()?.parse().ok()?;

    for line in body.lines() {
        let cand = line.trim();
        if cand.parse::<Ipv4Addr>().is_ok() {
            return Some((status, cand.to_string()));
        }
    }
    Some((status, String::new()))
}

pub fn test_http_proxy(ip: Ipv4Addr, port: u16, timeout_ms: u64) -> Option<(String, u32)> {
    let addr = SocketAddr::V4(SocketAddrV4::new(ip, port));
    let timeout = Duration::from_millis(timeout_ms);

    let t0 = Instant::now();
    let mut s1 = TcpStream::connect_timeout(&addr, timeout).ok()?;
    let _ = s1.set_read_timeout(Some(timeout));
    let _ = s1.set_write_timeout(Some(timeout));

    let req1 = b"GET http://api.ipify.org/ HTTP/1.1\r\nHost: api.ipify.org\r\nUser-Agent: Mozilla/5.0\r\nConnection: close\r\n\r\n";
    s1.write_all(req1).ok()?;

    let response1 = read_http_response(&mut s1, Instant::now() + timeout, MAX_HTTP_BYTES)?;
    let (status1, exit_ip) = parse_http_status_and_ip(&response1)?;
    if status1 != 200 || exit_ip.is_empty() {
        return None;
    }
    let ms1 = t0.elapsed().as_millis() as u32;
    drop(s1);

    // Second check: Cloudflare generate_204
    let t1 = Instant::now();
    if let Ok(mut s2) = TcpStream::connect_timeout(&addr, timeout) {
        let _ = s2.set_read_timeout(Some(timeout));
        let _ = s2.set_write_timeout(Some(timeout));
        let req2 = b"GET http://cp.cloudflare.com/generate_204 HTTP/1.1\r\nHost: cp.cloudflare.com\r\nConnection: close\r\n\r\n";
        if s2.write_all(req2).is_ok() {
            if let Some(response2) = read_http_response(&mut s2, Instant::now() + timeout, MAX_HTTP_BYTES) {
                if let Some((status2, _)) = parse_http_status_and_ip(&response2) {
                    if (200..400).contains(&status2) {
                        let ms2 = t1.elapsed().as_millis() as u32;
                        return Some((exit_ip, (ms1 + ms2) / 2));
                    }
                }
            }
        }
    }

    Some((exit_ip, ms1))
}

pub fn test_socks5_proxy(ip: Ipv4Addr, port: u16, timeout_ms: u64) -> Option<(String, u32)> {
    let addr = SocketAddr::V4(SocketAddrV4::new(ip, port));
    let short_to = Duration::from_millis(timeout_ms.min(2200));
    let full_to = Duration::from_millis(timeout_ms);

    let t0 = Instant::now();
    let mut stream = TcpStream::connect_timeout(&addr, short_to).ok()?;
    let _ = stream.set_read_timeout(Some(short_to));
    let _ = stream.set_write_timeout(Some(short_to));

    // SOCKS5 Greeting
    stream.write_all(&[0x05, 0x01, 0x00]).ok()?;
    let mut greet = [0u8; 2];
    stream.read_exact(&mut greet).ok()?;
    // Only "no authentication" was offered, so that is the only acceptable choice.
    if greet[0] != 0x05 || greet[1] != 0x00 {
        return None;
    }

    let _ = stream.set_read_timeout(Some(full_to));
    // SOCKS5 CONNECT to api.ipify.org:80
    let domain = b"api.ipify.org";
    let mut req = Vec::with_capacity(4 + 1 + domain.len() + 2);
    req.extend_from_slice(&[0x05, 0x01, 0x00, 0x03, domain.len() as u8]);
    req.extend_from_slice(domain);
    req.extend_from_slice(&80u16.to_be_bytes());
    stream.write_all(&req).ok()?;

    let mut hdr = [0u8; 4];
    stream.read_exact(&mut hdr).ok()?;
    if hdr[0] != 0x05 || hdr[1] != 0x00 || hdr[2] != 0x00 {
        return None;
    }
    match hdr[3] {
        0x01 => {
            let mut skip = [0u8; 6];
            stream.read_exact(&mut skip).ok()?;
        }
        0x03 => {
            let mut dlen = [0u8; 1];
            stream.read_exact(&mut dlen).ok()?;
            let mut skip = vec![0u8; dlen[0] as usize + 2];
            stream.read_exact(&mut skip).ok()?;
        }
        0x04 => {
            let mut skip = [0u8; 18];
            stream.read_exact(&mut skip).ok()?;
        }
        _ => return None,
    }

    let http_req = b"GET / HTTP/1.1\r\nHost: api.ipify.org\r\nUser-Agent: Mozilla/5.0\r\nConnection: close\r\n\r\n";
    stream.write_all(http_req).ok()?;
    let response = read_http_response(&mut stream, Instant::now() + full_to, MAX_HTTP_BYTES)?;
    let (status, exit_ip) = parse_http_status_and_ip(&response)?;
    if status != 200 || exit_ip.is_empty() {
        return None;
    }
    let avg_ms = t0.elapsed().as_millis() as u32;
    Some((exit_ip, avg_ms))
}

pub fn test_socks4_proxy(ip: Ipv4Addr, port: u16, timeout_ms: u64) -> Option<(String, u32)> {
    let addr = SocketAddr::V4(SocketAddrV4::new(ip, port));
    let timeout = Duration::from_millis(timeout_ms);

    let t0 = Instant::now();
    let mut stream = TcpStream::connect_timeout(&addr, timeout).ok()?;
    let _ = stream.set_read_timeout(Some(timeout));
    let _ = stream.set_write_timeout(Some(timeout));

    let mut req = Vec::new();
    req.extend_from_slice(&[0x04, 0x01]);
    req.extend_from_slice(&80u16.to_be_bytes());
    req.extend_from_slice(&[0x00, 0x00, 0x00, 0x01, 0x00]);
    req.extend_from_slice(b"api.ipify.org\0");
    stream.write_all(&req).ok()?;

    let mut resp = [0u8; 8];
    stream.read_exact(&mut resp).ok()?;
    if resp[0] != 0x00 || resp[1] != 0x5A {
        return None;
    }

    let http_req = b"GET / HTTP/1.1\r\nHost: api.ipify.org\r\nConnection: close\r\n\r\n";
    stream.write_all(http_req).ok()?;
    let response = read_http_response(&mut stream, Instant::now() + timeout, MAX_HTTP_BYTES)?;
    let (status, exit_ip) = parse_http_status_and_ip(&response)?;
    if status != 200 || exit_ip.is_empty() {
        return None;
    }
    let avg_ms = t0.elapsed().as_millis() as u32;
    Some((exit_ip, avg_ms))
}

pub fn check_proxy_all(
    ip: Ipv4Addr,
    port: u16,
    timeout_ms: u64,
    banner_hint: &str,
    skip_ssh: bool,
    preferred_proto: Option<&str>,
) -> Option<(String, String, u32)> {
    if skip_ssh && banner_hint.to_ascii_uppercase().starts_with("SSH-") {
        return None;
    }

    let mut order = vec!["http", "socks5", "socks4"];
    if let Some(pref) = preferred_proto {
        if let Some(pos) = order.iter().position(|&x| x == pref) {
            order.remove(pos);
            order.insert(0, pref);
        }
    } else if matches!(port, 1080 | 1081 | 9050 | 9150 | 10808) {
        order = vec!["socks5", "http", "socks4"];
    }

    for proto in order {
        let res = match proto {
            "socks5" => test_socks5_proxy(ip, port, timeout_ms),
            "http" => test_http_proxy(ip, port, timeout_ms),
            "socks4" => test_socks4_proxy(ip, port, timeout_ms),
            _ => None,
        };
        if let Some((exit_ip, avg_ms)) = res {
            return Some((proto.to_string(), exit_ip, avg_ms));
        }
    }
    None
}

// ============================================================================
// PIPELINE RUNNER & RECURRING MONITOR (MULTI-THREADED, STREAMING TO DISK)
// ============================================================================
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum ScanMode {
    SmartPipeline,
    RecurringMonitor,
    PortScanOnly,
    ProxyOnly,
}

#[derive(Clone, Debug)]
pub struct ScanConfig {
    pub rules: Vec<TargetRule>,
    pub mode: ScanMode,
    pub recurring_interval_sec: u32,
    pub recurring_max_rounds: u32,
    pub port_concurrency: usize,
    pub proxy_concurrency: usize,
    pub port_timeout_ms: u64,
    pub proxy_timeout_ms: u64,
    pub skip_ssh: bool,
}

#[derive(Clone, Debug)]
pub enum UiEvent {
    StatusText(String),
    Progress(u32), // 0..=100
    OpenPortFound(OpenPortRecord),
    ProxyUpdated(ProxyRecord),
    Counters {
        round: u32,
        port_checked: u64,
        port_total: u64,
        open_total: u64,
        proxy_total: u64,
        flapping_total: u64,
    },
    Finished,
}

fn send_until_stopped<T>(
    sender: &mpsc::SyncSender<T>,
    mut value: T,
    stop_flag: &AtomicBool,
) -> bool {
    loop {
        if stop_flag.load(Ordering::Relaxed) {
            return false;
        }
        match sender.try_send(value) {
            Ok(()) => return true,
            Err(mpsc::TrySendError::Full(returned)) => {
                value = returned;
                thread::yield_now();
            }
            Err(mpsc::TrySendError::Disconnected(_)) => return false,
        }
    }
}

pub fn run_pipeline(
    cfg: ScanConfig,
    stop_flag: Arc<AtomicBool>,
    ui_tx: mpsc::Sender<UiEvent>,
) {
    let _ = fs::create_dir_all("output");
    let open_file = File::create("output/open_ports.txt").ok().map(|f| Arc::new(Mutex::new(BufWriter::new(f))));
    let proxy_file = File::create("output/verified_proxies.txt").ok().map(|f| Arc::new(Mutex::new(BufWriter::new(f))));
    let csv_file = File::create("output/verified_proxies.csv").ok().map(|f| {
        let mut bw = BufWriter::new(f);
        let _ = writeln!(bw, "Proxy,Protocol,Exit_IP,Online,Stability,Flaps,Uptime_Pct,Ping_ms,Method");
        Arc::new(Mutex::new(bw))
    });

    let total_targets = count_total_targets(&cfg.rules).max(1);
    let is_recurring = cfg.mode == ScanMode::RecurringMonitor;
    let proxy_tracker: Arc<Mutex<HashMap<(Ipv4Addr, u16), ProxyRecord>>> = Arc::new(Mutex::new(HashMap::new()));

    let open_total_counter = Arc::new(AtomicUsize::new(0));
    let mut round_num: u32 = 0;

    while !stop_flag.load(Ordering::Relaxed) {
        round_num += 1;

        if is_recurring && cfg.recurring_max_rounds > 0 && round_num > cfg.recurring_max_rounds {
            break;
        }

        let _ = ui_tx.send(UiEvent::StatusText(format!(
            "[Round #{}] Scanning {} target ports...",
            round_num, total_targets
        )));
        let _ = ui_tx.send(UiEvent::Progress(0));

        let port_checked = Arc::new(AtomicUsize::new(0));
        let open_this_round: Arc<Mutex<HashSet<(Ipv4Addr, u16)>>> = Arc::new(Mutex::new(HashSet::new()));
        // Tracked proxies whose port was actually scanned this round (open or closed).
        // Only these may be marked offline at the end of the round.
        let scanned_round: Arc<Mutex<HashSet<(Ipv4Addr, u16)>>> = Arc::new(Mutex::new(HashSet::new()));

        let p_workers = cfg.port_concurrency.clamp(4, 1000).min(total_targets as usize);
        let (s1_tx, s1_rx) = mpsc::sync_channel::<(Ipv4Addr, u16, String)>(p_workers * 3);
        let s1_rx = Arc::new(Mutex::new(s1_rx));

        let x_workers = if cfg.mode == ScanMode::PortScanOnly {
            0
        } else {
            cfg.proxy_concurrency.clamp(4, 400).min(total_targets as usize)
        };
        let (s2_tx, s2_rx) = mpsc::sync_channel::<OpenPortRecord>(x_workers.max(1) * 4);
        let s2_rx = Arc::new(Mutex::new(s2_rx));

        let mut s2_handles = Vec::with_capacity(x_workers);
        for _ in 0..x_workers {
            let rx = Arc::clone(&s2_rx);
            let stop = Arc::clone(&stop_flag);
            let tracker = Arc::clone(&proxy_tracker);
            let tx_ui = ui_tx.clone();
            let pf = proxy_file.clone();
            let cf = csv_file.clone();
            let proxy_to = cfg.proxy_timeout_ms;
            let skip_ssh = cfg.skip_ssh;

            s2_handles.push(thread::spawn(move || {
                loop {
                    if stop.load(Ordering::Relaxed) {
                        break;
                    }
                    let item = {
                        let lock = rx.lock().unwrap();
                        lock.recv()
                    };
                    let op = match item {
                        Ok(v) => v,
                        Err(_) => break,
                    };

                    let key = (op.ip, op.port);
                    let pref_proto = {
                        let t = tracker.lock().unwrap();
                        t.get(&key).map(|r| r.proto.clone())
                    };

                    let check_res = check_proxy_all(
                        op.ip,
                        op.port,
                        proxy_to,
                        &op.banner,
                        skip_ssh,
                        pref_proto.as_deref(),
                    );

                    if let Some((proto, exit_ip, avg_ms)) = check_res {
                        let mut t = tracker.lock().unwrap();
                        let updated = if let Some(prev) = t.get_mut(&key) {
                            if !prev.online {
                                prev.flaps += 1;
                            }
                            prev.checks_total += 1;
                            prev.checks_up += 1;
                            prev.online = true;
                            prev.avg_ms = avg_ms;
                            prev.tcp_ms = op.tcp_ms;
                            prev.exit_ip = exit_ip.clone();
                            prev.clone()
                        } else {
                            let missed = if is_recurring { round_num.saturating_sub(1) } else { 0 };
                            let rec = ProxyRecord {
                                ip: op.ip,
                                port: op.port,
                                proto: proto.clone(),
                                exit_ip: exit_ip.clone(),
                                avg_ms,
                                tcp_ms: op.tcp_ms,
                                online: true,
                                checks_total: missed + 1,
                                checks_up: 1,
                                checks_down: missed,
                                flaps: if missed > 0 { 1 } else { 0 },
                                method: op.method.clone(),
                            };
                            if t.len() < 5000 {
                                t.insert(key, rec.clone());
                            }
                            if let Some(ref f) = pf {
                                if let Ok(mut w) = f.lock() {
                                    let _ = writeln!(w, "{}://{}:{}", proto, op.ip, op.port);
                                    let _ = w.flush();
                                }
                            }
                            if let Some(ref f) = cf {
                                if let Ok(mut w) = f.lock() {
                                    let _ = writeln!(
                                        w,
                                        "{}:{},{},{},true,{},{},{},{},{}",
                                        op.ip,
                                        op.port,
                                        proto,
                                        exit_ip,
                                        if rec.is_flapping() { "Flapping" } else { "Stable" },
                                        rec.flaps,
                                        rec.uptime_pct(),
                                        avg_ms,
                                        op.method
                                    );
                                    let _ = w.flush();
                                }
                            }
                            rec
                        };
                        drop(t);
                        let _ = tx_ui.send(UiEvent::ProxyUpdated(updated));
                    } else {
                        let mut t = tracker.lock().unwrap();
                        if let Some(prev) = t.get_mut(&key) {
                            if prev.online {
                                prev.flaps += 1;
                            }
                            prev.checks_total += 1;
                            prev.checks_down += 1;
                            prev.online = false;
                            let cloned = prev.clone();
                            drop(t);
                            let _ = tx_ui.send(UiEvent::ProxyUpdated(cloned));
                        }
                    }
                }
            }));
        }

        let mut s1_handles = Vec::with_capacity(p_workers);
        for _ in 0..p_workers {
            let rx = Arc::clone(&s1_rx);
            let stop = Arc::clone(&stop_flag);
            let s2_sender = s2_tx.clone();
            let tx_ui = ui_tx.clone();
            let of = open_file.clone();
            let checked_ref = Arc::clone(&port_checked);
            let open_tot_ref = Arc::clone(&open_total_counter);
            let open_round_ref = Arc::clone(&open_this_round);
            let scanned_round_ref = Arc::clone(&scanned_round);
            let tracker_ref = Arc::clone(&proxy_tracker);
            let mode = cfg.mode;
            let port_to = cfg.port_timeout_ms;

            s1_handles.push(thread::spawn(move || {
                loop {
                    if stop.load(Ordering::Relaxed) {
                        break;
                    }
                    let item = {
                        let lock = rx.lock().unwrap();
                        lock.recv()
                    };
                    let (ip, port, m_label) = match item {
                        Ok(v) => v,
                        Err(_) => break,
                    };

                    if mode == ScanMode::ProxyOnly {
                        let _ = send_until_stopped(
                            &s2_sender,
                            OpenPortRecord {
                                ip,
                                port,
                                tcp_ms: 0,
                                service: "Direct".to_string(),
                                banner: String::new(),
                                method: m_label,
                            },
                            &stop,
                        );
                    } else if let Some(op) = scan_tcp_port(ip, port, port_to, &m_label) {
                        if round_num == 1 {
                            open_tot_ref.fetch_add(1, Ordering::Relaxed);
                            if let Some(ref f) = of {
                                if let Ok(mut w) = f.lock() {
                                    let _ = writeln!(
                                        w,
                                        "{}:{}\t{}\t{}ms\t{}",
                                        op.ip, op.port, op.service, op.tcp_ms, op.banner
                                    );
                                    let _ = w.flush();
                                }
                            }
                            let _ = tx_ui.send(UiEvent::OpenPortFound(op.clone()));
                        }
                        if is_recurring {
                            if let Ok(mut set) = open_round_ref.lock() {
                                if set.len() < 5000 {
                                    set.insert((op.ip, op.port));
                                }
                            }
                        }
                        if mode != ScanMode::PortScanOnly {
                            let _ = send_until_stopped(&s2_sender, op, &stop);
                        }
                    } else if is_recurring {
                        // Closed port: only relevant for proxies we already track,
                        // which keeps this set bounded by the tracker size.
                        let tracked = match tracker_ref.lock() {
                            Ok(t) => t.contains_key(&(ip, port)),
                            Err(_) => false,
                        };
                        if tracked {
                            if let Ok(mut set) = scanned_round_ref.lock() {
                                if set.len() < 5000 {
                                    set.insert((ip, port));
                                }
                            }
                        }
                    }

                    let done = checked_ref.fetch_add(1, Ordering::Relaxed) + 1;
                    if done % 15 == 0 || done as u64 == total_targets {
                        let pct = ((done as u64 * 100) / total_targets).min(100) as u32;
                        let _ = tx_ui.send(UiEvent::Progress(pct));
                        let (p_cnt, f_cnt) = {
                            if let Ok(t) = tracker_ref.try_lock() {
                                let fc = t.values().filter(|v| v.is_flapping()).count() as u64;
                                (t.len() as u64, fc)
                            } else {
                                (0, 0)
                            }
                        };
                        let _ = tx_ui.send(UiEvent::Counters {
                            round: round_num,
                            port_checked: done as u64,
                            port_total: total_targets,
                            open_total: open_tot_ref.load(Ordering::Relaxed) as u64,
                            proxy_total: p_cnt,
                            flapping_total: f_cnt,
                        });
                    }
                }
            }));
        }

        drop(s2_tx);

        stream_targets(&cfg.rules, &stop_flag, |ip, port, label| {
            let _ = send_until_stopped(
                &s1_tx,
                (ip, port, label.to_string()),
                &stop_flag,
            );
        });
        drop(s1_tx);

        for h in s1_handles {
            let _ = h.join();
        }

        if is_recurring && !stop_flag.load(Ordering::Relaxed) {
            let open_set = open_this_round.lock().unwrap();
            let scanned_set = scanned_round.lock().unwrap();
            let mut t = proxy_tracker.lock().unwrap();
            for (k, prev) in t.iter_mut() {
                if !open_set.contains(k) && scanned_set.contains(k) {
                    if prev.online {
                        prev.flaps += 1;
                    }
                    prev.checks_total += 1;
                    prev.checks_down += 1;
                    prev.online = false;
                    let _ = ui_tx.send(UiEvent::ProxyUpdated(prev.clone()));
                }
            }
        }

        for h in s2_handles {
            let _ = h.join();
        }

        let (p_cnt, f_cnt) = {
            let t = proxy_tracker.lock().unwrap();
            let fc = t.values().filter(|v| v.is_flapping()).count() as u64;
            if is_recurring {
                if let Ok(f) = File::create("output/verified_proxies.csv") {
                    let mut bw = BufWriter::new(f);
                    let _ = writeln!(bw, "Proxy,Protocol,Exit_IP,Online,Stability,Flaps,Uptime_Pct,Ping_ms,Method");
                    for r in t.values() {
                        let _ = writeln!(
                            bw,
                            "{}:{},{},{},{},{},{},{},{},{}",
                            r.ip,
                            r.port,
                            r.proto,
                            r.exit_ip,
                            r.online,
                            if r.is_flapping() { "Flapping" } else { "Stable" },
                            r.flaps,
                            r.uptime_pct(),
                            r.avg_ms,
                            r.method
                        );
                    }
                    let _ = bw.flush();
                }
            }
            (t.len() as u64, fc)
        };
        let _ = ui_tx.send(UiEvent::Counters {
            round: round_num,
            port_checked: total_targets,
            port_total: total_targets,
            open_total: open_total_counter.load(Ordering::Relaxed) as u64,
            proxy_total: p_cnt,
            flapping_total: f_cnt,
        });
        let _ = ui_tx.send(UiEvent::Progress(100));

        if !is_recurring || stop_flag.load(Ordering::Relaxed) {
            break;
        }
        if cfg.recurring_max_rounds > 0 && round_num >= cfg.recurring_max_rounds {
            break;
        }

        for rem in (1..=cfg.recurring_interval_sec).rev() {
            if stop_flag.load(Ordering::Relaxed) {
                break;
            }
            let _ = ui_tx.send(UiEvent::StatusText(format!(
                "🔄 Round #{} finished — Next Round #{} in {}s... (Proxies: {} | Flapping: {})",
                round_num,
                round_num + 1,
                rem,
                p_cnt,
                f_cnt
            )));
            thread::sleep(Duration::from_secs(1));
        }
    }

    let (p_cnt, f_cnt) = {
        let t = proxy_tracker.lock().unwrap();
        let fc = t.values().filter(|v| v.is_flapping()).count() as u64;
        (t.len() as u64, fc)
    };
    let _ = ui_tx.send(UiEvent::StatusText(format!(
        "✅ Finished! Open Ports: {} | Verified Proxies: {} | Flapping: {} (Saved in /output)",
        open_total_counter.load(Ordering::Relaxed),
        p_cnt,
        f_cnt
    )));
    let _ = ui_tx.send(UiEvent::Finished);
}

// ============================================================================
// UNIT TESTS (pure helpers only: no sockets, no threads)
// ============================================================================
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bounded_pipeline_send_exits_promptly_when_stopped() {
        let (tx, _rx) = mpsc::sync_channel(1);
        tx.send(1_u8).expect("fill channel");
        let stop = AtomicBool::new(true);
        assert!(!send_until_stopped(&tx, 2_u8, &stop));
    }

    #[test]
    fn port_expression_is_expanded_and_deduplicated() {
        assert_eq!(expand_ports_dedup("22 22 80 1-3 2"), vec![22, 80, 1, 2, 3]);
        assert_eq!(expand_ports_dedup("3-1"), vec![1, 2, 3]);
        assert!(expand_ports_dedup("0 70000 nonsense").is_empty());
        assert_eq!(expand_ports_dedup("80,443; 8080"), vec![80, 443, 8080]);
    }

    #[test]
    fn header_end_is_found_only_after_blank_line() {
        assert_eq!(find_header_end(b"HTTP/1.1 200 OK\r\n\r\n"), Some(19));
        assert_eq!(find_header_end(b"HTTP/1.1 200 OK\r\n"), None);
        assert_eq!(find_header_end(b""), None);
    }

    #[test]
    fn content_length_is_parsed_case_insensitively() {
        let head = b"HTTP/1.1 200 OK\r\ncontent-LENGTH: 11\r\n\r\n";
        assert_eq!(header_content_length(head), Some(11));
        assert_eq!(header_content_length(b"HTTP/1.1 204 No Content\r\n\r\n"), None);
        assert_eq!(
            header_content_length(b"HTTP/1.1 200 OK\r\nContent-Length: abc\r\n\r\n"),
            None
        );
    }

    #[test]
    fn status_and_exit_ip_are_extracted() {
        let raw = b"HTTP/1.1 200 OK\r\nContent-Length: 11\r\n\r\n203.0.113.7";
        let (status, ip) = parse_http_status_and_ip(raw).expect("parsed");
        assert_eq!(status, 200);
        assert_eq!(ip, "203.0.113.7");

        let body_without_ip = b"HTTP/1.1 403 Forbidden\r\n\r\nnope";
        let (status, ip) = parse_http_status_and_ip(body_without_ip).expect("parsed");
        assert_eq!(status, 403);
        assert!(ip.is_empty());

        assert!(parse_http_status_and_ip(b"garbage").is_none());
    }

    #[test]
    fn service_names_are_guessed_from_port_and_banner() {
        assert_eq!(guess_service_name(22, ""), "SSH");
        assert_eq!(guess_service_name(12345, "SSH-2.0-OpenSSH_9.6"), "SSH");
        assert_eq!(guess_service_name(12345, "HTTP/1.1 200 OK"), "HTTP");
        assert_eq!(guess_service_name(12345, ""), "TCP/Open");
    }
}
