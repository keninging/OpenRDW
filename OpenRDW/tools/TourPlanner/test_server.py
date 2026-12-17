"""Loopback tests with a fake chat-completions provider and no credentials."""

from http.client import HTTPConnection
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from copy import deepcopy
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


def guidance_request():
    remaining = ["ROBOT_01", "SPACE_01"]
    return {
        "schemaVersion": "keyboard-guidance.v1",
        "sessionId": "keyboard-session-1",
        "decisionId": 2,
        "stateVersion": 17,
        "reason": "poi-reached",
        "task": {
            "intent": "Visit science exhibits",
            "theme": "Science",
            "currentPoiId": "AI_01",
            "requiredPoiIds": remaining.copy(),
            "visitedPoiIds": ["AI_01"],
            "remainingPoiIds": remaining.copy(),
            "allowedTransitions": [
                {"from": "AI_01", "to": "ROBOT_01"},
                {"from": "ROBOT_01", "to": "SPACE_01"},
                {"from": "AI_01", "to": "SPACE_01"},
                {"from": "SPACE_01", "to": "ROBOT_01"},
            ],
            "timeBudgetSeconds": 120,
            "remainingTimeSeconds": 75.0,
        },
        "state": {
            "coordinateFrames": {"virtual": "unity_world_xz", "physical": "tracking_space_xz"},
            "virtualPositionMeters": {"x": 1.25, "z": -2.5},
            "virtualHeadingDegrees": 90.0,
            "physicalPositionMeters": {"x": 0.5, "z": 1.0},
            "physicalHeadingDegrees": 45.0,
            "speedMetersPerSecond": 0.4,
            "moving": True,
            "inReset": False,
            "resetJustEnded": False,
            "resetEventVersion": 3,
            "clearanceMeters": 0.8,
        },
        "candidates": [
            {
                "id": "candidate-robot",
                "nextPoiId": "ROBOT_01",
                "name": "Robotics",
                "description": "Robotics exhibit",
                "routeLengthMeters": 8.0,
                "estimatedTravelSeconds": 20.0,
                "turnAngleDegrees": -35.0,
                "reachable": True,
                "required": True,
                "visitOrder": ["ROBOT_01", "SPACE_01"],
            },
            {
                "id": "candidate-space",
                "nextPoiId": "SPACE_01",
                "name": "Space",
                "description": "Space exhibit",
                "routeLengthMeters": 12.0,
                "estimatedTravelSeconds": 30.0,
                "turnAngleDegrees": 60.0,
                "reachable": True,
                "required": True,
                "visitOrder": ["SPACE_01", "ROBOT_01"],
            },
        ],
    }


def model_guidance(request, candidate_id="candidate-robot"):
    return {
        "schemaVersion": request["schemaVersion"],
        "sessionId": request["sessionId"],
        "decisionId": request["decisionId"],
        "stateVersion": request["stateVersion"],
        "selectedCandidateId": candidate_id,
    }


def dual_guidance_request(motion="Keyboard", model="keyboard.waypoint.v1"):
    request = guidance_request()
    request["schemaVersion"] = server.DUAL_GUIDANCE_VERSION
    request["semanticPlan"] = request.pop("task")
    request["state"].update(motionMode=motion, motionModel=model)
    for candidate in request["candidates"]:
        candidate["affordance"] = {
            field: candidate.pop(field) for field in ("routeLengthMeters", "estimatedTravelSeconds", "turnAngleDegrees")
        }
        candidate["prediction"] = {
            "motionModel": model, "expectedResets": 2.0, "resetProbability": 0.8,
            "cvar": 3.0, "minimumClearanceMeters": 0.2, "estimatedSeconds": 35.0,
        }
    return request


def ours_guidance_request():
    request = dual_guidance_request("HMD", "hmd.waypoint.v1")
    request["schemaVersion"] = server.OURS_GUIDANCE_VERSION
    request["semanticPlan"]["intent"] = "继续参观机器人与太空展品"
    request["context"] = {
        "planVersion": 2, "originalIntent": "参观科技展览",
        "plan": {"theme": "Science", "selectedOptionalPoiIds": [], "visitOrder": list(POIS[:3])},
        "pois": [{"id": poi, "name": poi, "description": "Fixture exhibit", "tags": ["science"],
                  "connectedPoiIds": [other for other in POIS if other != poi]} for poi in POIS],
        "guidanceHistory": [{"decisionId": 1, "segmentId": 1, "nextPoiId": "AI_01",
                             "semanticGuidance": "我们先了解人工智能。"}],
        "predictionSettings": {
            "motionModel": "hmd.waypoint.v1", "nominalSpeedMetersPerSecond": 1.2,
            "nominalTurnDegreesPerSecond": 90, "sampleCount": 20, "randomSeed": 20261207,
            "minimumSpeedMultiplier": 0.9, "maximumSpeedMultiplier": 1.1, "tailQuantile": 0.8,
            "interpretation": "configured_waypoint_scenarios_not_calibrated_human_probability",
        },
        "feedback": {"observations": 1, "resetCountMae": 0.5},
        "candidateSearch": {"limit": 24, "generated": 2, "truncated": False},
    }
    for item in request["candidates"]:
        item["evaluation"] = {
            "nextSegment": dict(item["prediction"], expectedResets=1, estimatedSeconds=20),
            "remainingTour": deepcopy(item["prediction"]), "legacyResetCounts": [1, 2, 1],
            "remainingRouteLengthMeters": 20,
        }
    return request


def ours_model_response(request):
    return dict(model_guidance(request), nextPoiId="ROBOT_01", semanticGuidance="接下来参观机器人展品，延续刚才的人工智能主题。")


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
        cls.service.guidance_tour = server.make_model_planner(base, "mock-model", "fake-key", timeout_seconds=2, guidance=True)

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

    def test_ours_dual_output_forwards_context_and_sets_provider_identity(self):
        request = ours_guidance_request()
        self.provider.reply = (200, json.dumps(ours_model_response(request)), 0)
        status, response = self.post("/tour/guidance", request)
        self.assertEqual(status, 200)
        self.assertEqual(response["nextPoiId"], "ROBOT_01")
        self.assertIn("机器人", response["semanticGuidance"])
        self.assertEqual(response["modelSource"], "127.0.0.1/mock-model")
        forwarded = json.loads(self.provider.last_request[1]["messages"][1]["content"])
        self.assertEqual(forwarded, request)
        self.assertIn("visitor guide", self.provider.last_request[1]["messages"][0]["content"])

    def test_ours_rejects_route_text_and_correlation_errors(self):
        request = ours_guidance_request()
        valid = ours_model_response(request)
        invalid = [dict(valid, nextPoiId="SPACE_01"), dict(valid, selectedCandidateId="invented"),
                   dict(valid, semanticGuidance=""), dict(valid, semanticGuidance=" " * 5),
                   dict(valid, semanticGuidance="文" * 1001), dict(valid, semanticGuidance="hello\x00"),
                   dict(valid, semanticGuidance="\ud800"),
                   dict(valid, stateVersion=99), dict(valid, modelSource="forged")]
        missing = dict(valid)
        del missing["semanticGuidance"]
        invalid.append(missing)
        for reply in invalid:
            with self.subTest(reply=reply):
                self.provider.reply = (200, json.dumps(reply), 0)
                self.assertEqual(self.post("/tour/guidance", request)[0], 502)

    def test_ours_unicode_limit_counts_code_points(self):
        request = ours_guidance_request()
        self.provider.reply = (200, json.dumps(dict(ours_model_response(request), semanticGuidance="🛰" * 1000)), 0)
        self.assertEqual(self.post("/tour/guidance", request)[0], 200)

    def test_ours_rejects_invalid_context_before_calling_provider(self):
        source = ours_guidance_request()
        mutations = [
            lambda x: x["context"].update(planVersion=0),
            lambda x: x["context"]["plan"].update(visitOrder=["UNKNOWN"]),
            lambda x: x["context"]["guidanceHistory"][0].update(decisionId=x["decisionId"]),
            lambda x: x["context"]["guidanceHistory"][0].update(nextPoiId=[]),
            lambda x: x["context"]["predictionSettings"].update(sampleCount=0),
            lambda x: x["context"]["predictionSettings"].update(motionModel="autopilot.shadow.v1"),
            lambda x: x["candidates"][0]["evaluation"]["nextSegment"].update(expectedResets=float("nan")),
            lambda x: x["candidates"][0]["evaluation"].update(legacyResetCounts=[1]),
            lambda x: x["candidates"][0]["evaluation"].update(remainingTour={}),
            lambda x: x["context"]["candidateSearch"].update(truncated="false"),
        ]
        for mutate in mutations:
            request = deepcopy(source)
            mutate(request)
            self.provider.last_request = None
            with self.subTest(request=request):
                self.assertEqual(self.post("/tour/guidance", request)[0], 400)
                self.assertIsNone(self.provider.last_request)

    def test_ours_rejects_provider_narration_and_duplicate_fields(self):
        request = ours_guidance_request()
        raw = json.dumps(ours_model_response(request))
        for content in ("```json\n" + raw + "\n```", raw[:-1] + ', "nextPoiId": "SPACE_01"}'):
            self.provider.reply = (200, content, 0)
            self.assertEqual(self.post("/tour/guidance", request)[0], 502)

    def test_goal_plan_is_a_set_even_if_preference_is_disconnected_or_first_is_pinned(self):
        request = dict(initial_request(), timeLimitEnabled=False, timeBudgetSeconds=0)
        plan = model_plan(*reversed(REQUIRED))
        self.provider.reply = (200, json.dumps(plan), 0)
        self.assertEqual(self.post("/tour/plan", request), (200, plan))
        self.assertEqual(self.provider.last_request[1]["messages"][0]["content"], server.GOAL_SYSTEM_PROMPT)
        self.assertEqual(self.post("/tour/plan", initial_request())[0], 502)
        for invalid in (model_plan("AI_01"), model_plan(*REQUIRED, "AI_01"),
                        model_plan(*REQUIRED, "unknown", optional=["unknown"])):
            self.provider.reply = (200, json.dumps(invalid), 0)
            self.assertEqual(self.post("/tour/plan", request)[0], 502)

    def test_zero_budget_requires_explicit_boolean_false(self):
        task = dict(initial_request(), timeBudgetSeconds=0)
        self.assertFalse(server.validate_request(task))
        for enabled in (0, "false", None, True):
            self.assertFalse(server.validate_request(dict(task, timeLimitEnabled=enabled)))
        self.assertFalse(server.validate_request(dict(initial_request(), timeLimitEnabled=False)))
        self.assertTrue(server.validate_request(dict(initial_request(), timeLimitEnabled=True)))
        self.assertTrue(server.validate_request(dict(task, timeLimitEnabled=False)))

    def test_goal_replan_cannot_discard_a_selected_optional(self):
        request = replan_request()
        request["task"].update(timeLimitEnabled=False, timeBudgetSeconds=0)
        request.update(remainingTimeSeconds=0, userRequestedPoiIds=[], reason="sustained_reset_risk")
        request["currentVisitOrder"].append("HISTORY_01")
        self.assertEqual(self.post("/tour/replan", request)[0], 200)
        self.assertEqual(self.provider.last_request[1]["messages"][0]["content"], server.GOAL_UPDATE_PROMPT)
        self.provider.reply = (200, json.dumps(model_plan("ROBOT_01", "SPACE_01")), 0)
        self.assertEqual(self.post("/tour/replan", request)[0], 502)

    def test_goal_guidance_ignores_time_but_requires_full_coverage_and_connected_orders(self):
        request = ours_guidance_request()
        task = request["semanticPlan"]
        task.update(timeLimitEnabled=False, timeBudgetSeconds=0, remainingTimeSeconds=0,
                    requiredPoiIds=list(POIS[:3]))
        for candidate in request["candidates"]:
            candidate["prediction"]["estimatedSeconds"] = 360
            candidate["evaluation"]["remainingTour"]["estimatedSeconds"] = 360
        self.provider.reply = (200, json.dumps(ours_model_response(request)), 0)
        self.assertEqual(self.post("/tour/guidance", request)[0], 200)
        task["remainingTimeSeconds"] = 1
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        task["remainingTimeSeconds"] = 0
        task["requiredPoiIds"].remove("SPACE_01")
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request["context"]["plan"]["selectedOptionalPoiIds"] = ["SPACE_01"]
        for item in request["candidates"]:
            item["required"] = item["nextPoiId"] in task["requiredPoiIds"]
        self.assertEqual(self.post("/tour/guidance", request)[0], 200)
        task["allowedTransitions"] = []
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)

    def test_goal_summary_groups_by_target_set_and_preserves_legacy_groups(self):
        from summarize_experiments import group_key
        plan = dict(order=["B", "A"], mode="Fixed", motionMode="Keyboard", timeBudgetSeconds=120)
        self.assertEqual(group_key(plan), group_key(dict(plan, timeLimitEnabled=True)))
        unlimited = dict(plan, timeBudgetSeconds=0, timeLimitEnabled=False, targetPoiIds=["A", "B"])
        self.assertEqual(group_key(unlimited), group_key(dict(unlimited, order=["A", "B"], targetPoiIds=["B", "A"])))
        self.assertNotEqual(group_key(plan), group_key(unlimited))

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

    def test_matrix_graph_preserves_direction_budget_and_empty_required_set(self):
        task = {
            "graphFormat": "tour-matrix.v1", "intent": "山水", "timeBudgetSeconds": 7,
            "firstPoiId": "", "requiredPoiIds": [], "pois": [{"id": "mirror"}, {"id": "painting"}],
            "travelSeconds": [[2, 3], [None, 4], [None, None]],
        }
        plan = model_plan("painting", optional=("painting",))
        self.provider.reply = (200, json.dumps(plan), 0)
        self.assertEqual(self.post("/tour/plan", task), (200, plan))
        self.assertEqual(json.loads(self.provider.last_request[1]["messages"][1]["content"]), task)
        update = dict(replan_request(), task=task, currentPoiId="mirror", visitedPoiIds=["mirror"],
                      remainingRequiredPoiIds=[], currentVisitOrder=["painting"], remainingTimeSeconds=4,
                      candidateRisks=[], userRequestedPoiIds=["painting"])
        self.assertEqual(self.post("/tour/replan", update), (200, plan))
        self.assertEqual(self.post("/tour/replan", dict(update, remainingTimeSeconds=3))[0], 502)
        reverse = model_plan("painting", "mirror", optional=("mirror", "painting"))
        self.provider.reply = (200, json.dumps(reverse), 0)
        self.assertEqual(self.post("/tour/plan", task)[0], 502)
        for matrix in ([[1, 2]], [[1, 2], [0, 4], [None, None]], [[1, 2], [None, True], [None, None]]):
            self.assertEqual(self.post("/tour/plan", dict(task, travelSeconds=matrix))[0], 400)

    def test_full_catalog_request_capacity_and_provider_identity(self):
        task = initial_request()
        task["pois"][0]["description"] = "museum " * 6000
        plan = model_plan(*REQUIRED)
        self.provider.reply = (200, json.dumps(plan), 0)
        connection = HTTPConnection("127.0.0.1", self.service.server_port, timeout=4)
        try:
            connection.request("POST", "/tour/plan", json.dumps(task), {"Content-Type": "application/json"})
            reply = connection.getresponse()
            self.assertEqual((reply.status, json.loads(reply.read())), (200, plan))
            self.assertEqual(reply.getheader("X-Tour-Model-Source"), "127.0.0.1/mock-model")
        finally:
            connection.close()

    def test_oversized_upload_returns_413_without_forwarding_or_waiting_for_body(self):
        for path in server.REQUEST_LIMIT_KIB:
            limit = server.request_limit_bytes(path)
            with self.subTest(path=path):
                for _ in range(5):
                    status, reply = self.post(path, {"payload": "x" * limit})
                    self.assertEqual(status, 413)
                    self.assertIn(str(limit), reply["error"])
                connection = HTTPConnection("127.0.0.1", self.service.server_port, timeout=2)
                try:
                    connection.request("POST", path, headers={
                        "Content-Type": "application/json", "Content-Length": str(limit + 1)})
                    response = connection.getresponse()
                    self.assertEqual(response.status, 413)
                    self.assertIn(str(limit), json.loads(response.read())["error"])
                finally:
                    connection.close()
        self.assertIsNone(self.provider.last_request)

    def test_replan_endpoint_accepts_requested_optional_and_forwards_risk(self):
        request = replan_request()
        status, plan = self.post("/tour/replan", request)
        self.assertEqual(status, 200, plan)
        self.assertEqual(plan["visitOrder"], ["HISTORY_01", "ROBOT_01", "SPACE_01"])
        _, payload = self.provider.last_request
        self.assertEqual(payload["messages"][0]["content"], server.REPLAN_SYSTEM_PROMPT)
        self.assertEqual(json.loads(payload["messages"][1]["content"]), request)

    def test_museum_dynamic_first_allows_optional_or_required_exhibit(self):
        request = self.museum_request()
        for first, order, optional in (
            ("227114", ("227114", "227495", "227492"), ("227114",)),
            ("227492", ("227492", "227495"), ()),
        ):
            with self.subTest(first=first):
                plan = model_plan(*order, optional=optional)
                self.provider.reply = (200, json.dumps(plan), 0)
                self.assertEqual(self.post("/tour/plan", request), (200, plan))

    def test_museum_rejects_invalid_initial_plans(self):
        request = self.museum_request()
        for plan in (
            model_plan("UNKNOWN", "227495", "227492", optional=("UNKNOWN",)),
            model_plan("227495", "227492", "227495"),
            model_plan("227495"),
            model_plan("227114", "227495", "227492"),
            model_plan("227492", "227114", "227495", optional=("227114",)),
        ):
            with self.subTest(plan=plan):
                self.provider.reply = (200, json.dumps(plan), 0)
                self.assertEqual(self.post("/tour/plan", request)[0], 502)
        good_plan = model_plan("227114", "227495", "227492", optional=("227114",))
        self.provider.reply = (200, json.dumps(good_plan), 0)
        self.assertEqual(self.post("/tour/plan", {**request, "timeBudgetSeconds": 11})[0], 502)
        self.assertEqual(self.post("/tour/plan", {**request, "timeBudgetSeconds": 12}), (200, good_plan))
        self.provider.reply = (503, "", 0)
        self.assertEqual(self.post("/tour/plan", request)[0], 502)

    def test_museum_replan_reuses_dynamic_first_task(self):
        task = self.museum_request()
        request = {
            "task": task, "currentPoiId": "227114", "visitedPoiIds": ["227114"],
            "currentTheme": "唐代器物", "currentVisitOrder": ["227495", "227492"],
            "remainingRequiredPoiIds": ["227495", "227492"], "remainingTimeSeconds": 10,
        }
        plan = model_plan("227495", "227492")
        self.provider.reply = (200, json.dumps(plan), 0)
        self.assertEqual(self.post("/tour/replan", request), (200, plan))

    @staticmethod
    def museum_request():
        ids = ("227114", "227495", "227492")
        return {
            "intent": "想先看单柄陶壶", "timeBudgetSeconds": 120, "firstPoiId": "",
            "requiredPoiIds": ["227495", "227492"],
            "pois": [
                {"id": ids[0], "connectedPoiIds": [ids[1]]},
                {"id": ids[1], "connectedPoiIds": [ids[2]]},
                {"id": ids[2], "connectedPoiIds": [ids[1]]},
            ],
            "routes": [{"from": origin, "to": target, "estimatedSeconds": 4}
                       for origin, target in (
                           ("START", ids[0]), ("START", ids[2]), (ids[0], ids[1]),
                           (ids[1], ids[2]), (ids[2], ids[1]),
                       )],
        }

    def test_guidance_endpoint_returns_correlated_selection_and_model_source(self):
        request = guidance_request()
        selected = model_guidance(request)
        self.provider.reply = (200, json.dumps(selected), 0)
        status, reply = self.post("/tour/guidance", request)
        self.assertEqual(status, 200)
        self.assertEqual(reply, {**selected, "modelSource": "127.0.0.1/mock-model"})
        _, payload = self.provider.last_request
        self.assertEqual(payload["messages"][0]["content"], server.GUIDANCE_SYSTEM_PROMPT)
        self.assertEqual(json.loads(payload["messages"][1]["content"]), request)

    def test_guidance_rejects_malformed_mismatched_and_invented_model_response(self):
        request = guidance_request()
        malformed = model_guidance(request)
        del malformed["stateVersion"]
        bad_responses = [malformed]
        mismatched = model_guidance(request)
        mismatched["stateVersion"] += 1
        bad_responses.append(mismatched)
        bad_responses.append(model_guidance(request, "invented-candidate"))
        for response in bad_responses:
            with self.subTest(response=response):
                self.provider.reply = (200, json.dumps(response), 0)
                self.assertEqual(self.post("/tour/guidance", request)[0], 502)

    def test_guidance_rejects_malformed_plans_and_nonfinite_values_before_provider(self):
        invalid_requests = []
        request = guidance_request()
        request["candidates"][0]["visitOrder"] = ["ROBOT_01", "ROBOT_01"]
        invalid_requests.append(request)
        request = guidance_request()
        request["task"]["remainingPoiIds"] = ["ROBOT_01"]
        request["candidates"] = [request["candidates"][0]]
        invalid_requests.append(request)
        request = guidance_request()
        request["candidates"][0]["reachable"] = False
        invalid_requests.append(request)
        request = guidance_request()
        request["state"]["virtualPositionMeters"]["x"] = float("nan")
        invalid_requests.append(request)
        request = guidance_request()
        request["candidates"][0]["routeLengthMeters"] = float("inf")
        invalid_requests.append(request)
        for request in invalid_requests:
            with self.subTest(request=request):
                self.provider.last_request = None
                self.assertEqual(self.post("/tour/guidance", request)[0], 400)
                self.assertIsNone(self.provider.last_request)

    def test_guidance_requires_supported_version_and_unique_candidate_mapping(self):
        request = guidance_request()
        request["schemaVersion"] = "keyboard-guidance.v2"
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request = guidance_request()
        request["candidates"][1]["id"] = request["candidates"][0]["id"]
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request = guidance_request()
        request["candidates"][1]["nextPoiId"] = request["candidates"][0]["nextPoiId"]
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)

    def test_guidance_checks_candidate_routes_from_current_poi(self):
        request = guidance_request()
        request["task"]["allowedTransitions"].remove({"from": "AI_01", "to": "ROBOT_01"})
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request = guidance_request()
        request["task"]["currentPoiId"] = "UNKNOWN"
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)

    def test_guidance_reports_provider_timeout_and_failure(self):
        request = guidance_request()
        response = json.dumps(model_guidance(request))
        current = self.service.guidance_tour
        base = f"http://127.0.0.1:{self.provider.server_port}/v1"
        try:
            self.service.guidance_tour = server.make_model_planner(
                base, "mock-model", "fake-key", timeout_seconds=0.1, guidance=True
            )
            self.provider.reply = (200, response, 0.3)
            self.assertEqual(self.post("/tour/guidance", request)[0], 504)
        finally:
            self.service.guidance_tour = current

        self.provider.reply = (503, response, 0)
        status, reply = self.post("/tour/guidance", request)
        self.assertEqual(status, 502)
        self.assertIn("HTTP 503", reply["error"])

    def test_guidance_rejects_stale_response_after_new_decision(self):
        previous_request = guidance_request()
        current_request = guidance_request()
        current_request["decisionId"] += 1
        current_request["stateVersion"] += 1
        self.provider.reply = (200, json.dumps(model_guidance(previous_request)), 0)
        status, reply = self.post("/tour/guidance", current_request)
        self.assertEqual(status, 502)
        self.assertIn("does not match the current Guidance request", reply["error"])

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

    def test_dual_guidance_accepts_all_motion_models_and_multiple_orders_with_one_next_poi(self):
        for motion, model in (("Keyboard", "keyboard.waypoint.v1"), ("HMD", "hmd.waypoint.v1"),
                              ("AutoPilot", "autopilot.shadow.v1")):
            with self.subTest(motion=motion):
                request = dual_guidance_request(motion, model)
                alternate = dict(request["candidates"][0], id="same-first-poi")
                request["candidates"].append(alternate)
                chosen = model_guidance(request, "same-first-poi")
                self.provider.reply = (200, json.dumps(chosen), 0)
                status, response = self.post("/tour/guidance", request)
                self.assertEqual((status, response["selectedCandidateId"]), (200, "same-first-poi"))
                self.assertEqual(self.provider.last_request[1]["messages"][0]["content"],
                                 server.DUAL_GUIDANCE_SYSTEM_PROMPT)

    def test_dual_guidance_rejects_invalid_metrics_and_obligations_before_provider(self):
        request = dual_guidance_request()
        request["candidates"][0]["prediction"]["estimatedSeconds"] = 76.0
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request = dual_guidance_request()
        request["candidates"][0]["prediction"]["motionModel"] = "autopilot.shadow.v1"
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        request = dual_guidance_request()
        request["candidates"][0]["visitOrder"].pop()
        self.assertEqual(self.post("/tour/guidance", request)[0], 400)
        self.assertIsNone(self.provider.last_request)

    def test_dual_guidance_rejects_unknown_selection_and_stale_version(self):
        request = dual_guidance_request()
        for result in (model_guidance(request, "invented"),
                       dict(model_guidance(request), stateVersion=request["stateVersion"] - 1)):
            self.provider.reply = (200, json.dumps(result), 0)
            self.assertEqual(self.post("/tour/guidance", request)[0], 502)

    def test_versioned_model1_replan_rejects_stale_and_illegal_results(self):
        request = replan_request()
        request["candidateRisks"] = []
        request["context"] = {"sessionId": "session", "decisionId": 2, "stateVersion": 5}
        plan = model_plan("HISTORY_01", "ROBOT_01", "SPACE_01", optional=("HISTORY_01",))
        self.provider.reply = (200, json.dumps(dict(plan, context=request["context"])), 0)
        self.assertEqual(self.post("/tour/replan", request), (200, plan))
        self.assertEqual(self.provider.last_request[1]["messages"][0]["content"], server.SEMANTIC_UPDATE_SYSTEM_PROMPT)
        stale = dict(request["context"], stateVersion=4)
        self.provider.reply = (200, json.dumps(dict(plan, context=stale)), 0)
        self.assertEqual(self.post("/tour/replan", request)[0], 502)
        self.provider.reply = (200, json.dumps(dict(model_plan(), context=request["context"])), 0)
        self.assertEqual(self.post("/tour/replan", request)[0], 502)

    def test_model1_and_model2_report_provider_timeout_and_failure(self):
        base = f"http://127.0.0.1:{self.provider.server_port}/v1"
        semantic_request = replan_request()
        semantic_request["context"] = {"sessionId": "session", "decisionId": 2, "stateVersion": 5}
        for endpoint, field, options, request in (
            ("replan", "replan_tour", {"replan": True}, semantic_request),
            ("guidance", "guidance_tour", {"guidance": True}, dual_guidance_request()),
        ):
            with self.subTest(endpoint=endpoint):
                current = getattr(self.service, field)
                try:
                    setattr(self.service, field, server.make_model_planner(
                        base, "mock-model", "fake-key", timeout_seconds=0.1, **options))
                    self.provider.reply = (200, "", 0.3)
                    self.assertEqual(self.post(f"/tour/{endpoint}", request)[0], 504)
                    self.provider.reply = (503, "", 0)
                    self.assertEqual(self.post(f"/tour/{endpoint}", request)[0], 502)
                finally:
                    setattr(self.service, field, current)

    def test_models_can_use_independent_providers_or_only_model1(self):
        env = {"MODEL1_BASE_URL": "http://localhost:8001/v1", "MODEL1_MODEL": "semantic", "MODEL1_API_KEY": "one"}
        self.assertEqual(server.read_provider_configuration(env), (
            ("http://localhost:8001/v1", "semantic", "one", 60), None))
        env.update(MODEL2_BASE_URL="http://localhost:8002/v1", MODEL2_MODEL="physical", MODEL2_API_KEY="two",
                   MODEL2_TIMEOUT_SECONDS="12")
        self.assertEqual(server.read_provider_configuration(env)[1],
                         ("http://localhost:8002/v1", "physical", "two", 12))


if __name__ == "__main__":
    unittest.main()
