use std::time::Instant;
fn main() {
    let mut d = String::new();
    for f in 0..200 {
        d += &format!("diff --git a/src/f{f}.cs b/src/f{f}.cs\n--- a/src/f{f}.cs\n+++ b/src/f{f}.cs\n@@ -0,0 +1,100 @@\n");
        for l in 0..100 { d += &format!("+    var value{l} = Compute(input, {l}); // ordinary added line number {l} of file {f}\n"); }
    }
    let req = serde_json::json!({"op":"scan","diff":d,"literals":["not-in-this-diff-at-all-1","another-credential-literal-2"],"paths":[]}).to_string();
    let t = Instant::now();
    for _ in 0..50 { std::hint::black_box(chargehand_diffscan::call(req.as_bytes())); }
    println!("rust-only {} ns per call ({} KiB)", t.elapsed().as_nanos() / 50, d.len() / 1024);
}
