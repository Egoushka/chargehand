//! Port of src/Shared/Chargehand.Kernel/DiffScan.cs (ADR 0039, 0059). Findings carry a pattern name and a path, never the matched text.
//! One C entry point takes UTF-8 JSON `{op, diff, text, literals, escaped, paths}` and returns UTF-8 JSON; the caller frees it with `diffscan_free`.
//! A `$` in the C# patterns also matches before a final newline; here that is `\n?\z`, so a path or text ending in a newline behaves the same.

use regex::{Regex, RegexSet};
use serde::{Deserialize, Serialize};
use std::sync::LazyLock;

static PATTERNS: LazyLock<Vec<(&'static str, Regex)>> = LazyLock::new(|| {
    [
        ("aws", r"AKIA[0-9A-Z]{16}"),
        ("private-key", r"-----BEGIN [A-Z ]*PRIVATE KEY-----"),
        ("github-token", r"gh[pousr]_[A-Za-z0-9_.-]{36,}|github_pat_[A-Za-z0-9_]{50,}"),
        ("anthropic-key", r"sk-ant-[A-Za-z0-9_-]{20,}"),
        ("slack-token", r"xox[baprs]-[A-Za-z0-9-]{10,}"),
    ]
    .into_iter()
    .map(|(k, p)| (k, Regex::new(p).unwrap()))
    .collect()
});
/// The five patterns as one set: a line is read once, not five times.
static PATTERN_SET: LazyLock<RegexSet> = LazyLock::new(|| RegexSet::new(PATTERNS.iter().map(|(_, p)| p.as_str())).unwrap());
static KEY_HEADER: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"-----BEGIN [A-Z ]*PRIVATE KEY-----").unwrap());
static KEY_FOOTER: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"-----END [A-Z ]*PRIVATE KEY-----").unwrap());
static SECRET_FILE: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)(?:(?:^|/)\.env(?:\..+)?|(?:^|/)id_(?:rsa|dsa|ecdsa|ed25519)|\.(?:pem|p12|pfx|key)|(?:^|/)\.netrc)\n?\z").unwrap());
static EXAMPLE_FILE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)(?:^|/)\.env\.(?:example|sample|template)\n?\z").unwrap());
static CI: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"^\.github/(?:workflows|actions)/|^\.gitlab-ci\.ya?ml\n?\z|^azure-pipelines\.ya?ml\n?\z|^\.circleci/|(?:^|/)Jenkinsfile\n?\z|^\.buildkite/|^bitbucket-pipelines\.yml\n?\z|^\.drone\.yml\n?\z").unwrap()
});

/// Length in UTF-16 code units, as `string.Length` in C#.
fn utf16_len(s: &str) -> usize {
    s.encode_utf16().count()
}

fn scan_text(text: &str, literals: &[String]) -> Vec<&'static str> {
    let mut kinds: Vec<&'static str> = PATTERN_SET.matches(text).into_iter().map(|i| PATTERNS[i].0).collect();
    if literals.iter().any(|l| utf16_len(l) >= 8 && text.contains(l.as_str())) {
        kinds.push("credential-literal");
    }
    kinds
}

#[derive(Serialize, PartialEq, Eq, Clone)]
struct Finding {
    kind: String,
    path: Option<String>,
}

fn scan(diff: &str, literals: &[String], paths: &[String]) -> Vec<Finding> {
    let mut findings: Vec<Finding> = Vec::new();
    let mut add = |f: Finding| {
        if !findings.contains(&f) {
            findings.push(f);
        }
    };
    let mut current: Option<&str> = None;
    let (mut in_hunk, mut after_old) = (false, false);
    for line in diff.split('\n') {
        if line.starts_with("diff --git ") {
            (current, in_hunk, after_old) = (None, false, false);
            continue;
        }
        if !in_hunk {
            if line.starts_with("--- ") {
                after_old = true;
                continue;
            }
            if after_old && line.starts_with("+++ ") {
                current = line.strip_prefix("+++ b/");
                after_old = false;
                continue;
            }
            after_old = false;
            in_hunk = line.starts_with("@@");
        }
        let Some(added) = line.strip_prefix('+') else { continue };
        for kind in scan_text(added, literals) {
            add(Finding { kind: kind.to_string(), path: current.map(str::to_string) });
        }
    }
    for p in paths {
        if SECRET_FILE.is_match(p) && !EXAMPLE_FILE.is_match(p) {
            add(Finding { kind: "secret-file".into(), path: Some(p.clone()) });
        }
    }
    findings
}

/// Emulates `PrivateKeyBlock`: `header.*?(footer|(?=")|$)` with Singleline; `$` also matches before a final newline.
fn redact_private_keys(text: &str) -> (String, bool) {
    let mut out = String::with_capacity(text.len());
    let mut found = false;
    let mut pos = 0;
    while let Some(h) = KEY_HEADER.find_at(text, pos) {
        let after = h.end();
        let footer = KEY_FOOTER.find_at(text, after);
        let quote = text[after..].find('"').map(|i| after + i);
        let end = if text.ends_with('\n') && text.len() > after { text.len() - 1 } else { text.len() };
        let end = end.max(after);
        let stop = [footer.map(|f| f.start()), quote, Some(end)].into_iter().flatten().min().unwrap();
        let block_end = match footer {
            Some(f) if f.start() == stop => f.end(),
            _ => stop,
        };
        out.push_str(&text[pos..h.start()]);
        out.push_str("[redacted:private-key]");
        pos = block_end;
        found = true;
        if block_end == h.start() {
            break;
        }
    }
    out.push_str(&text[pos..]);
    (out, found)
}

fn redact(text: &str, literals: &[String], escaped: &[String]) -> (String, Vec<&'static str>) {
    let mut kinds = Vec::new();
    let (mut text, found_key) = redact_private_keys(text);
    if found_key {
        kinds.push("private-key");
    }
    for (kind, p) in PATTERNS.iter() {
        if p.is_match(&text) {
            text = p.replace_all(&text, regex::NoExpand(&format!("[redacted:{kind}]"))).into_owned();
            kinds.push(kind);
        }
    }
    let mut found = false;
    for (i, literal) in literals.iter().enumerate() {
        if utf16_len(literal) < 8 {
            continue;
        }
        let mut forms = vec![literal.as_str()];
        if let Some(e) = escaped.get(i) {
            if e != literal {
                forms.push(e.as_str());
            }
        }
        for form in forms {
            if !form.is_empty() && text.contains(form) {
                text = text.replace(form, "[redacted]");
                found = true;
            }
        }
    }
    if found {
        kinds.push("credential-literal");
    }
    (text, kinds)
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct Request {
    op: String,
    diff: String,
    text: String,
    literals: Vec<String>,
    /// For `redact`: `escaped[i]` is the JSON-escaped form of `literals[i]`, which only the caller's serializer can name exactly.
    escaped: Vec<String>,
    paths: Vec<String>,
}

pub fn call(input: &[u8]) -> String {
    let req: Request = match serde_json::from_slice(input) {
        Ok(r) => r,
        Err(e) => return serde_json::json!({ "error": e.to_string() }).to_string(),
    };
    let v = match req.op.as_str() {
        "scan" => serde_json::json!({ "findings": scan(&req.diff, &req.literals, &req.paths) }),
        "scan_text" => serde_json::json!({ "kinds": scan_text(&req.text, &req.literals) }),
        "redact" => {
            let (text, kinds) = redact(&req.text, &req.literals, &req.escaped);
            serde_json::json!({ "text": text, "kinds": kinds })
        }
        "ci_paths" => serde_json::json!({ "paths": req.paths.iter().filter(|p| CI.is_match(p)).collect::<Vec<_>>() }),
        other => serde_json::json!({ "error": format!("unknown op {other}") }),
    };
    v.to_string()
}

/// # Safety
/// `input` must point to `len` readable bytes and `out_len` to a writable `usize`. Returns null when it cannot answer; free a non-null result with `diffscan_free`.
#[no_mangle]
pub unsafe extern "C" fn diffscan_call(input: *const u8, len: usize, out_len: *mut usize) -> *mut u8 {
    let result = std::panic::catch_unwind(|| call(unsafe { std::slice::from_raw_parts(input, len) }));
    match result {
        Ok(s) => {
            let b = s.into_bytes().into_boxed_slice();
            unsafe { *out_len = b.len() };
            Box::into_raw(b) as *mut u8
        }
        Err(_) => std::ptr::null_mut(),
    }
}

/// # Safety
/// `ptr`/`len` must be exactly what `diffscan_call` returned, freed once.
#[no_mangle]
pub unsafe extern "C" fn diffscan_free(ptr: *mut u8, len: usize) {
    if !ptr.is_null() {
        drop(unsafe { Box::from_raw(std::ptr::slice_from_raw_parts_mut(ptr, len)) });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{json, Value};

    fn run(v: Value) -> Value {
        serde_json::from_str(&call(v.to_string().as_bytes())).unwrap()
    }
    fn diff(added: &str) -> String {
        format!("diff --git a/f.txt b/f.txt\n--- a/f.txt\n+++ b/f.txt\n@@ -0,0 +1 @@\n+{added}\n")
    }

    #[test]
    fn finding_has_kind_and_path_not_text() {
        let aws = format!("AKIA{}", "IOSFODNN7EXAMPLE");
        let r = run(json!({"op":"scan","diff":diff(&aws),"paths":["f.txt"]}));
        assert_eq!(r, json!({"findings":[{"kind":"aws","path":"f.txt"}]}));
        assert!(!r.to_string().contains(&aws));
    }

    #[test]
    fn plus_plus_line_in_hunk_is_content() {
        let aws = format!("AKIA{}", "IOSFODNN7EXAMPLE");
        let r = run(json!({"op":"scan","diff":diff(&format!("++ {aws}"))}));
        assert_eq!(r["findings"][0]["path"], "f.txt");
    }

    #[test]
    fn private_key_block_runs_to_footer_quote_or_end() {
        let h = format!("-----BEGIN {}-----", "RSA PRIVATE KEY");
        let f = format!("-----END {}-----", "RSA PRIVATE KEY");
        let r = run(json!({"op":"redact","text":format!("a {h}\nxx\n{f} b")}));
        assert_eq!(r["text"], "a [redacted:private-key] b");
        let r = run(json!({"op":"redact","text":format!("{{\"k\":\"{h}\\nxx\",\"z\":1}}")}));
        assert_eq!(r["text"], "{\"k\":\"[redacted:private-key]\",\"z\":1}");
        let r = run(json!({"op":"redact","text":format!("{h} tail\n")}));
        assert_eq!(r["text"], "[redacted:private-key]\n");
    }

    #[test]
    fn literal_length_counts_utf16_units() {
        // 4 astral characters are 8 UTF-16 units: long enough, though only 4 chars.
        let lit = "\u{1F600}".repeat(4);
        let r = run(json!({"op":"scan_text","text":format!("x{lit}"),"literals":[lit]}));
        assert_eq!(r["kinds"], json!(["credential-literal"]));
    }

    #[test]
    fn ci_and_secret_paths() {
        let r = run(json!({"op":"ci_paths","paths":[".github/workflows/ci.yml","docs/ci.md","Jenkinsfile"]}));
        assert_eq!(r["paths"], json!([".github/workflows/ci.yml","Jenkinsfile"]));
        let r = run(json!({"op":"scan","diff":"","paths":[".env",".env.example","a/server.PEM"]}));
        assert_eq!(r["findings"].as_array().unwrap().len(), 2);
    }

    #[test]
    fn bad_input_is_an_error_not_a_panic() {
        assert!(call(b"nope").contains("error"));
    }
}
