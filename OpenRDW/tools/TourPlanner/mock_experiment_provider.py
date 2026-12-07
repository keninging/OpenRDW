"""Serve deterministic AutoPilot test plans through the real tour-planner HTTP handlers."""

import argparse
import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from time import sleep

import server


HISTORY = "HISTORY_01"
INITIAL_ORDER = ("AI_01", "ROBOT_01", "SPACE_01", HISTORY)


class MockModel(BaseHTTPRequestHandler):
    def do_POST(self):
        if self.path != "/v1/chat/completions":
            self.send_error(404)
            return

        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        request = json.loads(payload["messages"][-1]["content"])
        order, optional = self.model_plan(request)
        plan = {
            "theme": "Computing, robotics and space",
            "selectedOptionalPoiIds": optional,
            "visitOrder": order,
        }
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
        if "visitedPoiIds" not in request:
            return list(INITIAL_ORDER), [HISTORY]

        visited = set(request["visitedPoiIds"])
        intent = request.get("userIntent") or ""
        optional = list(request.get("userRequestedPoiIds") or [])
        if (intent in {"AddHistoryPlease", "StaleHistoryRequest"} or HISTORY in request["currentVisitOrder"]) and (
            HISTORY not in visited and HISTORY not in optional
        ):
            optional.append(HISTORY)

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
