"""Serve deterministic semantic plans and route choices through the tour-planner HTTP handlers."""

import argparse
import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from time import sleep

import server


HISTORY = "HISTORY_01"
INITIAL_ORDER = ("AI_01", "ROBOT_01", "SPACE_01", HISTORY)
MUSEUM_POIS = {"227114", "227495", "227492"}


class MockModel(BaseHTTPRequestHandler):
    def do_POST(self):
        if self.path != "/v1/chat/completions":
            self.send_error(404)
            return

        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        request = json.loads(payload["messages"][-1]["content"])
        if request.get("schemaVersion") in ("keyboard-guidance.v1", server.DUAL_GUIDANCE_VERSION, server.OURS_GUIDANCE_VERSION):
            task = request.get("semanticPlan", request.get("task"))
            if task["intent"] == "GuidanceProviderFailure":
                self.send_error(503)
                return
            plan = self.model_guidance(request)
        else:
            order, optional = self.model_plan(request)
            plan = {
                "theme": "唐代器物导览" if set(order) & MUSEUM_POIS else "Computing, robotics and space",
                "selectedOptionalPoiIds": optional,
                "visitOrder": order,
            }
            if "context" in request:
                plan["context"] = request["context"]
        content = json.dumps({"choices": [{"message": {"content": json.dumps(plan)}}]}).encode("utf-8")
        try:
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(content)))
            self.end_headers()
            self.wfile.write(content)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            # The supersession test cancels the original request.
            pass

    @staticmethod
    def model_plan(request):
        task = request.get("task", request)
        if not task.get("timeLimitEnabled", True):
            required = request.get("remainingRequiredPoiIds", task["requiredPoiIds"])
            intent = request.get("userIntent") or task["intent"]
            named = [poi["id"] for poi in task["pois"] if poi["id"] in intent or
                     (poi.get("name") and poi["name"] in intent)]
            order = list(dict.fromkeys(required + request.get("currentVisitOrder", []) +
                                       request.get("userRequestedPoiIds", []) + named))
            order = [poi for poi in order if poi not in request.get("visitedPoiIds", [])]
            if not order and "visitedPoiIds" not in request:
                order.append(task["pois"][0]["id"])
            return order, [poi for poi in order if poi not in required]
        if "visitedPoiIds" not in request:
            if request["firstPoiId"] == "":
                required = request["requiredPoiIds"]
                intent = request["intent"]
                first = next((poi["id"] for poi in request["pois"]
                              if poi["name"] in intent or poi["id"] in intent), None)
                durations = {(route["from"], route["to"]): route["estimatedSeconds"] for route in server.task_routes(request)}
                if first is None:
                    first = min(required or [target for origin, target in durations if origin == "START"],
                                key=lambda poi: (durations.get(("START", poi), float("inf")), poi))
                order = [first]
                remaining = set(required) - {first}
                while remaining:
                    target = min(remaining, key=lambda poi: (durations.get((order[-1], poi), float("inf")), poi))
                    order.append(target)
                    remaining.remove(target)
                return order, [poi for poi in order if poi not in required]
            return list(INITIAL_ORDER), [HISTORY]

        visited = set(request["visitedPoiIds"])
        intent = request.get("userIntent") or ""
        optional = list(request.get("userRequestedPoiIds") or [])
        optional_id = "227114" if not request["task"]["firstPoiId"] else HISTORY
        if (intent in {"AddHistoryPlease", "StaleHistoryRequest"} or optional_id in request["currentVisitOrder"]) and (
            optional_id not in visited and optional_id not in optional
        ):
            optional.append(optional_id)

        order = request["remainingRequiredPoiIds"] + optional
        if intent == "InvalidHistoryPlease":
            order, optional = [], []

        print(json.dumps({
            "visited": request["visitedPoiIds"],
            "intent": intent,
            "riskCandidates": len(request["candidateRisks"]),
            "modelVisitOrder": order,
        }), flush=True)
        if intent == "StaleHistoryRequest":
            sleep(1.5)
        return order, optional

    @staticmethod
    def model_guidance(request):
        intent = request.get("semanticPlan", request.get("task"))["intent"]
        result = {
            "schemaVersion": request["schemaVersion"],
            "sessionId": request["sessionId"],
            "decisionId": request["decisionId"],
            "stateVersion": request["stateVersion"],
            "selectedCandidateId": request["candidates"][0]["id"],
        }
        if request["schemaVersion"] == server.OURS_GUIDANCE_VERSION:
            selected = request["candidates"][0]
            if intent.startswith("MockOrder "):
                for poi in intent.split()[1:]:
                    match = next((item for item in request["candidates"] if item["nextPoiId"] == poi), None)
                    if match:
                        selected = match
                        break
                result["selectedCandidateId"] = selected["id"]
            result["nextPoiId"] = selected["nextPoiId"]
            result["semanticGuidance"] = "接下来前往“" + selected["name"] + "”展区。"
            if intent == "GuidanceWrongPoi":
                result["nextPoiId"] = "WRONG_POI"
            elif intent == "GuidanceEmptyText":
                result["semanticGuidance"] = ""
        if intent == "GuidanceInvalidCandidate":
            result["selectedCandidateId"] = "INVALID_MOCK_CANDIDATE"
        elif intent == "GuidanceStaleResponse":
            # Use a valid but mismatched version to exercise stale correlation rejection.
            result["stateVersion"] += 1
        elif intent == "GuidanceTimeout":
            sleep(6)
        print(json.dumps({
            "guidanceDecisionId": request["decisionId"],
            "intent": intent,
            "stateVersion": result["stateVersion"],
            "modelSelectedCandidate": result["selectedCandidateId"],
        }), flush=True)
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=0)
    parser.add_argument("--ready-file", type=Path, help="Write the local planner port once both listeners are ready.")
    args = parser.parse_args()
    with ThreadingHTTPServer(("127.0.0.1", 0), MockModel) as model, ThreadingHTTPServer(
        ("127.0.0.1", args.port), server.Handler
    ) as planner:
        thread = Thread(target=model.serve_forever, daemon=True)
        thread.start()
        try:
            base = f"http://127.0.0.1:{model.server_port}/v1"
            planner.plan_tour = server.make_model_planner(base, "local-mock", "local-mock", timeout_seconds=5)
            planner.replan_tour = server.make_model_planner(
                base, "local-mock", "local-mock", timeout_seconds=5, replan=True
            )
            planner.guidance_tour = server.make_model_planner(
                base, "local-mock", "local-mock", timeout_seconds=5, guidance=True
            )
            if args.ready_file is not None:
                args.ready_file.write_text(str(planner.server_port), encoding="ascii")
            print(f"Mock experiment planner ready at http://127.0.0.1:{planner.server_port}/tour/plan", flush=True)
            planner.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            model.shutdown()
            thread.join()


if __name__ == "__main__":
    main()
