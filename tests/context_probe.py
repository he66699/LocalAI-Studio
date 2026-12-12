import argparse
import json
import time
import urllib.error
import urllib.request
from pathlib import Path


NEEDLE = "VELA-5832"
FILLER = (
    "The archive records a careful account of local model serving, memory pressure, "
    "storage reads, and stable measurements across long contexts. "
)


def request_json(url, payload, timeout):
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(
        url,
        data=body,
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", errors="replace")
        raise RuntimeError(f"HTTP {error.code}: {detail}") from error


def token_count(base_url, text, timeout):
    result = request_json(
        f"{base_url}/tokenize",
        {"content": text, "parse_special": False},
        timeout,
    )
    return len(result["tokens"])


def build_prompt(base_url, target_tokens, timeout):
    lo = 1
    hi = max(2, target_tokens // 6)
    while token_count(base_url, FILLER * hi, timeout) < target_tokens:
        hi *= 2

    while lo < hi:
        mid = (lo + hi + 1) // 2
        if token_count(base_url, FILLER * mid, timeout) <= target_tokens:
            lo = mid
        else:
            hi = mid - 1

    repeats = lo
    left = repeats // 2
    right = repeats - left
    prompt = (
        FILLER * left
        + f"\nCHECKPOINT: {NEEDLE}\n"
        + FILLER * right
        + "\nReply with only the checkpoint code."
    )
    return prompt, token_count(base_url, prompt, timeout)


def run_target(base_url, target, timeout):
    prompt, raw_tokens = build_prompt(base_url, target, min(timeout, 120))
    payload = {
        "model": "Qwen4-35B-A3B",
        "messages": [{"role": "user", "content": prompt}],
        "temperature": 0,
        "max_tokens": 16,
        "stream": False,
    }
    started = time.monotonic()
    try:
        result = request_json(
            f"{base_url}/v1/chat/completions",
            payload,
            timeout,
        )
    except Exception as error:
        return {
            "target": target,
            "raw_content_tokens": raw_tokens,
            "error": str(error),
            "elapsed": round(time.monotonic() - started, 2),
        }

    reply = result["choices"][0]["message"]["content"].strip()
    return {
        "target": target,
        "raw_content_tokens": raw_tokens,
        "usage": result.get("usage"),
        "reply": reply,
        "exact": needle_match(reply),
        "timings": result.get("timings"),
        "elapsed": round(time.monotonic() - started, 2),
    }


def needle_match(reply):
    normalized = reply.upper().replace("_", "-").replace(" ", "")
    return NEEDLE in normalized


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("targets", nargs="+", type=int)
    parser.add_argument("--base-url", default="http://127.0.0.1:18080")
    parser.add_argument("--timeout", type=float, default=1200)
    parser.add_argument(
        "--out",
        type=Path,
        default=Path(__file__).parent / "logs" / "context-probe.jsonl",
    )
    args = parser.parse_args()

    args.out.parent.mkdir(parents=True, exist_ok=True)
    for target in args.targets:
        record = run_target(args.base_url, target, args.timeout)
        line = json.dumps(record, ensure_ascii=False)
        print(line, flush=True)
        with args.out.open("a", encoding="utf-8") as output:
            output.write(line + "\n")
        if "error" in record:
            break


if __name__ == "__main__":
    main()
