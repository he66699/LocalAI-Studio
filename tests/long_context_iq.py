import argparse
import json
import time
from pathlib import Path

from context_probe import request_json, token_count


FILLER = (
    "Archive note: this paragraph is neutral background material. "
    "It records routine observations without changing any test rule or answer. "
)

QUESTIONS = [
    (
        "Q1_SEQUENCE",
        "Q1: What is the next number in 3, 7, 16, 35, 74, ?",
        ["153"],
    ),
    (
        "Q2_RUNNERS",
        "Q2: Four runners A, B, C, D finished in positions 1 to 4. "
        "A finished immediately before B. C was neither first nor last. "
        "D finished immediately after C. Who finished first?",
        ["A"],
    ),
    (
        "Q3_GUILTY",
        "Q3: Exactly one of A, B and C is guilty. A says B did it. B says C did it. "
        "C says B is lying. The guilty person lies and both innocent people tell the truth. "
        "Who is guilty?",
        ["B"],
    ),
    (
        "Q4_BALLS",
        "Q4: An urn has 3 red and 2 blue balls. Two balls are drawn without replacement. "
        "What is the probability that both are blue? Give an exact fraction.",
        ["1/10", "0.1", "10%"],
    ),
    (
        "Q5_CIPHER",
        "Q5: A one-step backward alphabet shift decodes every letter. Decode IBQQZ.",
        ["HAPPY"],
    ),
    (
        "Q6_CODE",
        "Q6: What does this return? def pick(xs): out=[]; "
        "[(out.append(x//2)) for x in xs if x%2==0]; return out; "
        "pick([3,4,7,8,10]). Ignore semicolon style.",
        ["[2,4,5]", "2,4,5"],
    ),
    (
        "Q7_DRAW",
        "Q7: A bag has 4 red and 3 blue balls. Two are drawn without replacement. "
        "What is the probability of exactly one red ball? Give an exact fraction.",
        ["4/7"],
    ),
    (
        "Q8_TRAIN",
        "Q8: A 180 metre train travels at 30 metres per second through a 720 metre tunnel. "
        "How many seconds pass from the front entering until the rear exits?",
        ["30", "30s", "30 seconds"],
    ),
    (
        "Q9_DIRECTION",
        "Q9: Facing north, turn right three times, then left once. Which direction are you facing?",
        ["SOUTH"],
    ),
    (
        "Q10_CALIBRATION",
        "Q10: Use the three calibration facts from different parts of this document. "
        "Compute start plus increment minus deduction.",
        ["36"],
    ),
]

EXPECTED_KEYS = [key.split("_", 1)[0].lower() for key, _, _ in QUESTIONS]


def answer_schema():
    properties = {key: {"type": "string"} for key in EXPECTED_KEYS}
    return {
        "type": "json_schema",
        "json_schema": {
            "name": "intelligence_results",
            "strict": True,
            "schema": {
                "type": "object",
                "properties": properties,
                "required": EXPECTED_KEYS,
                "additionalProperties": False,
            },
        },
    }


def sections():
    return [
        "Calibration fact C1: the calibration start value is 17.\n" + QUESTIONS[0][1],
        QUESTIONS[1][1],
        QUESTIONS[2][1],
        "Calibration fact C2: the sensor increment is 28.\n" + QUESTIONS[3][1],
        QUESTIONS[4][1],
        QUESTIONS[5][1],
        QUESTIONS[6][1],
        QUESTIONS[7][1],
        "Calibration fact C3: the calibration deduction is 9.\n" + QUESTIONS[8][1],
        QUESTIONS[9][1],
    ]


def intro():
    return (
        "This is a long-context intelligence test. "
        "The numbered questions are separated by neutral archive filler. "
        "Read all sections, solve the questions, and return only the requested JSON object. "
        "Use short answers without explanations.\n\n"
    )


def exact_repeat_count(base_url, target_tokens):
    lo = 1
    hi = max(2, target_tokens // 8)
    while token_count(base_url, FILLER * hi, 60) < target_tokens:
        hi *= 2
    while lo < hi:
        mid = (lo + hi + 1) // 2
        if token_count(base_url, FILLER * mid, 60) <= target_tokens:
            lo = mid
        else:
            hi = mid - 1
    return lo


def build_long_prompt(base_url, target_tokens):
    body = sections()
    skeleton = intro() + "\n".join(body)
    skeleton_tokens = token_count(base_url, skeleton, 60)
    filler_budget = max(0, target_tokens - skeleton_tokens)
    repeat_targets = [
        round(filler_budget * fraction)
        for fraction in (0.09, 0.08, 0.09, 0.10, 0.09, 0.10, 0.10, 0.10, 0.10, 0.15)
    ]
    repeat_targets[-1] += filler_budget - sum(repeat_targets)
    repeats = [exact_repeat_count(base_url, value) for value in repeat_targets]

    def assemble(current_repeats):
        parts = [intro(), body[0], "\n"]
        for index in range(1, len(body)):
            parts.append(FILLER * current_repeats[index - 1])
            parts.append("\n")
            parts.append(body[index])
            parts.append("\n")
        parts.append(FILLER * current_repeats[-1])
        return "".join(parts)

    prompt = assemble(repeats)
    actual = token_count(base_url, prompt, 60)
    while actual < target_tokens:
        repeats[-1] += 1
        prompt = assemble(repeats)
        actual = token_count(base_url, prompt, 60)
    while actual > target_tokens and repeats[-1] > 1:
        repeats[-1] -= 1
        prompt = assemble(repeats)
        actual = token_count(base_url, prompt, 60)
    return prompt, actual


def normalize(value):
    return str(value).strip().upper().replace(" ", "").replace("_", "")


def score_answers(answers):
    details = {}
    points = 0
    for key, _, accepted in zip(EXPECTED_KEYS, QUESTIONS, [item[2] for item in QUESTIONS]):
        value = answers.get(key, "")
        accepted_normalized = {normalize(item) for item in accepted}
        correct = normalize(value) in accepted_normalized
        points += int(correct)
        details[key] = {
            "answer": value,
            "accepted": accepted,
            "correct": correct,
        }
    return points, details


def run_test(base_url, label, prompt, prompt_tokens, timeout):
    payload = {
        "model": "Qwen4-35B-A3B",
        "messages": [{"role": "user", "content": prompt}],
        "temperature": 0,
        "max_tokens": 1536,
        "reasoning_budget_tokens": 1024,
        "response_format": answer_schema(),
        "stream": False,
    }
    started = time.monotonic()
    result = request_json(f"{base_url}/v1/chat/completions", payload, timeout)
    elapsed = time.monotonic() - started
    content = result["choices"][0]["message"]["content"].strip()
    answers = json.loads(content)
    points, details = score_answers(answers)
    return {
        "label": label,
        "prompt_content_tokens": prompt_tokens,
        "usage": result.get("usage"),
        "timings": result.get("timings"),
        "elapsed": round(elapsed, 2),
        "score": points,
        "max_score": len(QUESTIONS),
        "answers": answers,
        "details": details,
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", default="http://127.0.0.1:18080")
    parser.add_argument("--target-tokens", type=int, default=255000)
    parser.add_argument("--timeout", type=float, default=1500)
    parser.add_argument("--skip-short", action="store_true")
    parser.add_argument("--short-only", action="store_true")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path(__file__).parent / "logs" / "intelligence-256k.jsonl",
    )
    args = parser.parse_args()

    short_prompt = intro() + "\n".join(sections())
    short_tokens = token_count(args.base_url, short_prompt, 60)
    if args.short_only:
        tests = [("short-control", short_prompt, short_tokens)]
    else:
        tests = [] if args.skip_short else [("short-control", short_prompt, short_tokens)]
        tests.append(
            (
                "256k-long",
                *build_long_prompt(args.base_url, args.target_tokens),
            )
        )

    args.out.parent.mkdir(parents=True, exist_ok=True)
    for label, prompt, prompt_tokens in tests:
        record = run_test(
            args.base_url,
            label,
            prompt,
            prompt_tokens,
            args.timeout,
        )
        line = json.dumps(record, ensure_ascii=False)
        print(line, flush=True)
        with args.out.open("a", encoding="utf-8") as output:
            output.write(line + "\n")


if __name__ == "__main__":
    main()
