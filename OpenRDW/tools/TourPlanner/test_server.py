"""Loopback tests with a fake chat-completions provider and no credentials."""

from http.client import HTTPConnection
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from threading import Thread
from time import sleep
import unittest

import server


POIS = ("AI_01", "ROBOT_01", "SPACE_01", "HISTORY_01")
REQUIRED = list(POIS[:3])


def initial_request():
    edges = (
        ("START", "AI_01", 2),
        ("AI_01", "ROBOT_01", 4),
        ("AI_01", "HISTORY_01", 3),
        ("ROBOT_01", "SPACE_01", 6),
        ("HISTORY_01", "ROBOT_01", 2),
        ("SPACE_01", "HISTORY_01", 3),
    )
    return {
        "intent": "Visit science exhibits",
        "timeBudgetSeconds": 120,
        "firstPoiId": "AI_01",
        "requiredPoiIds": REQUIRED.copy(),
        "pois": [
            {"id": poi, "connectedPoiIds": [target for origin, target, _ in edges if origin == poi]}
            for poi in POIS
        ],
        "routes": [{"from": origin, "to": target, "estimatedSeconds": duration} for origin, target, duration in edges],
    }


def replan_request():
    return {
        "task": initial_request(),
        "currentPoiId": "AI_01",
        "visitedPoiIds": ["AI_01"],
        "remainingRequiredPoiIds": ["ROBOT_01", "SPACE_01"],
        "currentTheme": "Science",
        "currentVisitOrder": ["ROBOT_01", "SPACE_01"],
        "remainingTimeSeconds": 11.0,
        "candidateRisks": [
            {
                "nextPoiId": "ROBOT_01",
                "order": ["ROBOT_01", "SPACE_01"],
                "expectedResetCount": 2.2,
                "resetProbability": 0.7,
                "cvar": 4.0,
                "minimumClearance": 0.5,
                "predictedSeconds": 25.0,
                "feasible": True,
            }
        ],
        "userIntent": "Please add computing history",
        "userRequestedPoiIds": ["HISTORY_01"],
        "reason": "visitor-update",
    }


def model_plan(*order, optional=()):
    return {"theme": "Science and computing", "visitOrder": list(order), "selectedOptionalPoiIds": list(optional)}


class QuietHandler(server.Handler):
    def log_message(self, *_):
        pass


class FakeProvider(BaseHTTPRequestHandler):
    def do_POST(self):
        self.server.last_request = (self.path, json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
        status, content, delay = self.server.reply
        sleep(delay)
        payload = json.dumps({"choices": [{"message": {"content": content}}]}).encode("utf-8")
        try:
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass

    def log_message(self, *_):
        pass


class TourPlannerIntegrationTests(unittest.TestCase):
    @classmethod
    def launch(cls, handler):
        httpd = ThreadingHTTPServer(("127.0.0.1", 0), handler)
        thread = Thread(target=httpd.serve_forever, daemon=True)
        cls.addClassCleanup(thread.join, 2)
        cls.addClassCleanup(httpd.server_close)
        cls.addClassCleanup(httpd.shutdown)
        thread.start()
        return httpd

    @classmethod
    def setUpClass(cls):
        cls.provider = cls.launch(FakeProvider)
        cls.service = cls.launch(QuietHandler)
        base = f"http://127.0.0.1:{cls.provider.server_port}/v1"
        cls.service.plan_tour = server.make_model_planner(base, "mock-model", "fake-key", timeout_seconds=2)
        cls.service.replan_tour = server.make_model_planner(base, "mock-model", "fake-key", timeout_seconds=2, replan=True)

    def setUp(self):
        self.provider.last_request = None
        self.provider.reply = (200, json.dumps(model_plan("HISTORY_01", "ROBOT_01", "SPACE_01", optional=("HISTORY_01",))), 0)

    def post(self, route, body):
        connection = HTTPConnection("127.0.0.1", self.service.server_port, timeout=4)
        try:
            connection.request("POST", route, json.dumps(body), {"Content-Type": "application/json"})
            response = connection.getresponse()
            return response.status, json.loads(response.read())
        finally:
            connection.close()

    def test_initial_endpoint_preserves_original_contract(self):
        request = initial_request()
        plan = model_plan(*REQUIRED)
        self.provider.reply = (200, json.dumps(plan), 0)
        status, reply = self.post("/tour/plan", request)
        self.assertEqual((status, reply), (200, plan))
        path, payload = self.provider.last_request
        self.assertEqual(path, "/v1/chat/completions")
        self.assertEqual(payload["response_format"], {"type": "json_object"})
        self.assertEqual(payload["messages"][0]["content"], server.SYSTEM_PROMPT)
        self.assertEqual(json.loads(payload["messages"][1]["content"]), request)

    def test_replan_endpoint_accepts_requested_optional_and_forwards_risk(self):
        request = replan_request()
        status, plan = self.post("/tour/replan", request)
        self.assertEqual(status, 200, plan)
        self.assertEqual(plan["visitOrder"], ["HISTORY_01", "ROBOT_01", "SPACE_01"])
        _, payload = self.provider.last_request
        self.assertEqual(payload["messages"][0]["content"], server.REPLAN_SYSTEM_PROMPT)
        self.assertEqual(json.loads(payload["messages"][1]["content"]), request)

    def test_schema_rejects_unknown_duplicate_and_wrongly_typed_fields(self):
        bad_outputs = (
            '{"theme":"x","visitOrder":[],"selectedOptionalPoiIds":[],"gain":1.4}',
            '{"theme":"x","theme":"y","visitOrder":[],"selectedOptionalPoiIds":[]}',
            '{"theme":"x","visitOrder":"AI_01","selectedOptionalPoiIds":[]}',
            '{"theme":"x","visitOrder":["ROBOT_01","ROBOT_01"],"selectedOptionalPoiIds":[]}',
            '{"theme":"\\ud800","visitOrder":[],"selectedOptionalPoiIds":[]}',
            '{"theme":"  ","visitOrder":[],"selectedOptionalPoiIds":[]}',
            '{"theme":"x","visitOrder":[]}',
        )
        for value in bad_outputs:
            with self.subTest(value=value):
                self.provider.reply = (200, value, 0)
                status, _ = self.post("/tour/replan", replan_request())
                self.assertEqual(status, 502)

    def test_semantic_validation_rejects_invalid_suffixes(self):
        bad_plans = (
            model_plan("AI_01", "HISTORY_01", "ROBOT_01", "SPACE_01", optional=("AI_01", "HISTORY_01")),
            model_plan("HISTORY_01", "ROBOT_01", optional=("HISTORY_01",)),
            model_plan("ROBOT_01", "SPACE_01"),
            model_plan("HISTORY_01", "SPACE_01", "ROBOT_01", optional=("HISTORY_01",)),
            model_plan("HISTORY_01", "ROBOT_01", "SPACE_01", "UNKNOWN", optional=("HISTORY_01", "UNKNOWN")),
        )
        for plan in bad_plans:
            with self.subTest(plan=plan):
                self.provider.reply = (200, json.dumps(plan), 0)
                status, _ = self.post("/tour/replan", replan_request())
                self.assertEqual(status, 502)

        request = replan_request()
        request["remainingTimeSeconds"] = 10.99
        self.provider.reply = (200, json.dumps(model_plan("HISTORY_01", "ROBOT_01", "SPACE_01", optional=("HISTORY_01",))), 0)
        self.assertEqual(self.post("/tour/replan", request)[0], 502)

    def test_empty_suffix_requires_all_obligations_met(self):
        self.provider.reply = (200, json.dumps(model_plan()), 0)
        self.assertEqual(self.post("/tour/replan", replan_request())[0], 502)
        request = replan_request()
        request.update(currentPoiId="SPACE_01", visitedPoiIds=REQUIRED, remainingRequiredPoiIds=[], currentVisitOrder=[],
                       userRequestedPoiIds=[], remainingTimeSeconds=0, candidateRisks=[])
        self.assertEqual(self.post("/tour/replan", request), (200, model_plan()))

    def test_bad_context_and_nonfinite_candidate_data_are_rejected_before_provider(self):
        request = replan_request()
        request["remainingRequiredPoiIds"] = ["ROBOT_01"]
        self.assertEqual(self.post("/tour/replan", request)[0], 400)
        request = replan_request()
        request["candidateRisks"][0]["resetProbability"] = float("nan")
        self.assertEqual(self.post("/tour/replan", request)[0], 400)
        request = replan_request()
        request["userRequestedPoiIds"] = ["AI_01"]
        self.assertEqual(self.post("/tour/replan", request)[0], 400)
        self.assertIsNone(self.provider.last_request)

    def test_provider_timeout_and_oversize_are_reported(self):
        current = self.service.replan_tour
        base = f"http://127.0.0.1:{self.provider.server_port}/v1"
        try:
            self.service.replan_tour = server.make_model_planner(base, "mock-model", "fake-key", timeout_seconds=0.1, replan=True)
            self.provider.reply = (200, "", 0.3)
            self.assertEqual(self.post("/tour/replan", replan_request())[0], 504)
        finally:
            self.service.replan_tour = current

        self.provider.reply = (200, "a" * server.MAX_PROVIDER_BYTES, 0)
        self.assertEqual(self.post("/tour/replan", replan_request())[0], 502)


if __name__ == "__main__":
    unittest.main()
