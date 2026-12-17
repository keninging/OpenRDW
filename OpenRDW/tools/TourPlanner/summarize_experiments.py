"""Aggregate the completed OpenRDW JSONL trials in an experiment folder."""

import argparse
from collections import defaultdict
import csv
import json
import math
from pathlib import Path
from statistics import mean


def load_session(path):
    with path.open(encoding="utf-8-sig") as source:
        events = [json.loads(line) for line in source if line.strip()]
    if not events or events[0]["eventName"] != "plan":
        raise ValueError(f"{path} has no opening plan event.")
    if events[-1]["eventName"] != "trial_end":
        raise ValueError(f"{path} has no terminal trial_end event.")
    plan, result = events[0], events[-1]
    if not plan.get("mode") or any(event["sessionId"] != plan["sessionId"] for event in events):
        raise ValueError(f"{path} is missing experiment configuration or contains multiple sessions.")
    if "tourCompleted" not in result:
        raise ValueError(f"{path} is from an earlier telemetry format.")
    return plan, result, events


def read_ratings(path):
    if path is None:
        return {}
    ratings = {}
    with path.open(encoding="utf-8-sig", newline="") as source:
        for row in csv.DictReader(source):
            session = row["sessionId"].strip()
            score = float(row["semanticCoherence"])
            if not session or session in ratings or not 1 <= score <= 5:
                raise ValueError("Each session needs one semantic-coherence score on the 1–5 scale.")
            ratings[session] = score
    return ratings


def average(values):
    values = list(values)
    return mean(values) if values else None


def calibration(observations):
    grouped = [[] for _ in range(5)]
    for probability, occurred in observations:
        grouped[min(4, int(probability * 5))].append((probability, occurred))
    return [
        {
            "lowerBound": index / 5,
            "upperBound": (index + 1) / 5,
            "count": len(group),
            "meanForecast": average(probability for probability, _ in group),
            "observedFrequency": average(occurred for _, occurred in group),
        }
        for index, group in enumerate(grouped)
    ]


def summarize_group(sessions, ratings):
    trials = []
    pairs = []
    observations = []
    decisions = []
    candidates = []
    trace = []
    for plan, result, events in sessions:
        trials.append(result)
        trace.append({
            "sessionId": plan["sessionId"],
            "initialVisitOrder": plan["order"],
            "modelSource": plan.get("modelSource") or plan.get("planSource"),
            "predictionSettings": {key: plan.get(key) for key in (
                "motionModel", "nominalScenarioSpeed", "requestedSamples", "randomSeed", "riskWeight",
                "tailQuantile", "minimumSpeedMultiplier", "maximumSpeedMultiplier", "candidateLimit",
                "decisionTimeLimitSeconds")},
            "targetPoiIds": result.get("targetPoiIds"),
            "remainingPoiIds": result.get("remainingPoiIds"),
            "targetPoiCoverage": result.get("targetPoiCoverage"),
            "completionReason": result.get("completionReason") or result.get("status"),
            "routeSources": [e.get("modelSource") for e in events if e["eventName"] == "segment_committed"],
            "fallbackReasons": [e["fallbackReason"] for e in events if e.get("fallbackReason")],
            "truncatedDecisions": [e["decisionId"] for e in events
                                   if e["eventName"] == "route_search" and e.get("candidatesTruncated")],
            "resourceLimitedDecisions": [e["decisionId"] for e in events
                                         if e["eventName"] == "route_search" and e.get("resourceExhausted")],
        })
        for event in events:
            kind = event["eventName"]
            if kind == "decision":
                decisions.append(event["elapsedMilliseconds"])
            elif kind == "candidate" and event.get("reason") in ("", "final", "ours_candidates", None) and event["elapsedMilliseconds"] > 0:
                candidates.append(event["elapsedMilliseconds"])
            elif kind == "poi_reached" and event.get("predictionObservationCount", 0):
                paired_expected = event["meanResets"] if event["observedPrediction"] else event["predictedResets"]
                if paired_expected >= 0:
                    pairs.append({
                        "sessionId": plan["sessionId"], "segmentId": event["segmentId"],
                        "simulatedSeconds": event["simulatedSeconds"],
                        "expectedResets": paired_expected, "actualResets": event["resets"],
                        "error": event["resetCountError"],
                    })
                if event["observedPrediction"]:
                    observations.append((event["resetProbability"], int(event["resets"] > 0)))

    bins = calibration(observations)
    ece = sum(abs(entry["meanForecast"] - entry["observedFrequency"]) * entry["count"]
              for entry in bins if entry["count"]) / len(observations) if observations else None
    latency = sorted(decisions)
    scored = [ratings[trial["sessionId"]] for trial in trials if trial["sessionId"] in ratings]
    clearance = [trial["actualMinimumClearance"] for trial in trials if trial["observedMotionSteps"]]
    steps = sum(trial["observedMotionSteps"] for trial in trials)
    distance = sum(trial["actualDistance"] for trial in trials)
    reset_count = sum(trial["resets"] for trial in trials)
    intervals = sum(trial["resetIntervalCount"] for trial in trials)
    completed = [trial for trial in trials if trial["tourCompleted"]]
    return {
        "trials": len(trials),
        "totalResetCount": reset_count,
        "meanResetsPerTrial": reset_count / len(trials),
        "resetsPerVirtualMeter": reset_count / distance if distance else None,
        "minimumClearanceMeters": min(clearance) if clearance else None,
        "safetyViolationRatePerObservedStep": sum(trial["safetyViolationSteps"] for trial in trials) / steps if steps else None,
        "resetIntervals": intervals,
        "tebrSeconds": sum(trial["tebrSeconds"] * trial["resetIntervalCount"] for trial in trials) / intervals if intervals else None,
        "vdbrMeters": sum(trial["vdbrMeters"] * trial["resetIntervalCount"] for trial in trials) / intervals if intervals else None,
        "tourCompletionRate": len(completed) / len(trials),
        "meanTargetPoiCoverage": average(trial["targetPoiCoverage"] for trial in trials if "targetPoiCoverage" in trial),
        "sessionDetails": trace,
        "meanRequiredPoiCoverage": mean(trial["requiredPoiCoverage"] for trial in trials),
        "meanCompletionSimulatedSeconds": average(trial["simulatedSeconds"] for trial in completed),
        "meanCompletionWallSeconds": average(trial["wallSeconds"] for trial in completed),
        "semanticCoherenceRatedTrials": len(scored),
        "meanSemanticCoherence": average(scored),
        "resetCountMae": average(abs(pair["error"]) for pair in pairs),
        "probabilityObservations": len(observations),
        "brierScore": average((probability - occurred) ** 2 for probability, occurred in observations),
        "probabilityCalibrationEce": ece,
        "probabilityCalibrationBins": bins if observations else None,
        "meanScenarioPrecision": average(
            event["predictionConfidence"]
            for _, _, events in sessions for event in events
            if event["eventName"] == "poi_reached" and event["observedPrediction"]
        ),
        "meanCandidatePredictionMilliseconds": average(candidates),
        "meanDecisionMilliseconds": average(latency),
        "p95DecisionMilliseconds": latency[math.ceil(0.95 * len(latency)) - 1] if latency else None,
        "pairedErrorsBySessionAndSegment": pairs,
    }


def group_key(plan):
    timed = plan.get("timeLimitEnabled", True)
    goals = plan["order"] if timed else sorted(plan["targetPoiIds"])
    return plan["mode"], plan["motionMode"], timed, plan["timeBudgetSeconds"], tuple(goals)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, help="Folder containing the selected trial JSONL files")
    parser.add_argument("--ratings", type=Path, help="CSV with sessionId and semanticCoherence headers")
    args = parser.parse_args()
    try:
        sessions = [load_session(path) for path in sorted(args.folder.rglob("Tour-*.jsonl"))]
        if not sessions:
            raise ValueError("The folder contains no Tour-*.jsonl files.")
        ids = {plan["sessionId"] for plan, _, _ in sessions}
        if len(ids) != len(sessions):
            raise ValueError("A session appears in more than one log file.")
        ratings = read_ratings(args.ratings)
        if set(ratings) - ids:
            raise ValueError("A coherence rating refers to a session outside the experiment folder.")
        groups = defaultdict(list)
        for session in sessions:
            groups[group_key(session[0])].append(session)
        summaries = [
            {
                "mode": mode,
                "motionMode": motion,
                "timeLimitEnabled": timed,
                "timeBudgetSeconds": budget,
                ("initialVisitOrder" if timed else "initialTargetPoiIds"): list(order),
                **summarize_group(group, ratings),
            }
            for (mode, motion, timed, budget, order), group in sorted(groups.items())
        ]
        print(json.dumps({"groups": summaries}, ensure_ascii=False, indent=2, allow_nan=False))
    except (KeyError, OSError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
