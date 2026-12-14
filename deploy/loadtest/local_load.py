"""Quick local equivalent of board-load.js (for machines without k6). Usage: python3 local_load.py BASE USERS SECONDS"""
import asyncio, json, random, statistics, sys, time, urllib.parse
import aiohttp

BASE, USERS, SECONDS = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
PW = "LoadTest!Passw0rd"
lat = {"board": [], "move": [], "dashboard": [], "search": []}
errors = {"http": 0, "graphql": 0, "conflict": 0, "rule": 0}
statuses = {}
THINK = 1.0  # seconds between a user's actions, like a person working the board

async def gql(s, token, query, variables=None, op=None):
    if op is None:  # setup: pace ourselves under the per-user rate limit
        for _ in range(30):
            async with s.post(f"{BASE}/graphql", json={"query": query, "variables": variables or {}}, headers={"Authorization": f"Bearer {token}"} if token else {}) as r:
                if r.status != 429: return await r.json(content_type=None)
            await asyncio.sleep(1)
        raise RuntimeError("setup kept hitting the rate limit")
    t0 = time.perf_counter()
    async with s.post(f"{BASE}/graphql", json={"query": query, "variables": variables or {}}, headers={"Authorization": f"Bearer {token}"} if token else {}) as r:
        body = await r.json(content_type=None) if r.status == 200 else None
        if op: lat[op].append((time.perf_counter() - t0) * 1000)
        statuses[r.status] = statuses.get(r.status, 0) + 1
        if r.status != 200: errors["http"] += 1; return None
        return body

async def main():
    async with aiohttp.ClientSession(connector=aiohttp.TCPConnector(limit=USERS * 2)) as s:
        stamp = int(time.time())
        async with s.post(f"{BASE}/api/auth/register", json={"organisationName": f"Load {stamp}", "displayName": "Owner", "email": f"owner-{stamp}@load.test", "password": PW}) as r:
            owner = (await r.json())["accessToken"]
        p = (await gql(s, owner, 'mutation { createProject(input: { name: "Load", key: "LOAD" }) { id workflowId } }'))["data"]["createProject"]
        wfs = (await gql(s, owner, "query { workflows { id stages { id } } }"))["data"]["workflows"]
        stages = [x["id"] for x in next(w for w in wfs if w["id"] == p["workflowId"])["stages"]][:4]
        for i in range(200):
            await gql(s, owner, 'mutation($p: UUID!, $t: String!) { createTask(input: { projectId: $p, title: $t }) { id } }', {"p": p["id"], "t": f"Task {i}"})
        tokens = []
        for i in range(USERS):
            link = (await gql(s, owner, 'mutation($e: String!) { inviteMember(input: { email: $e, displayName: "U", tier: MANAGER, sendEmail: false }) { link } }', {"e": f"u{i}-{stamp}@load.test"}))["data"]["inviteMember"]["link"]
            tok = urllib.parse.unquote(link.split("token=")[1])
            async with s.post(f"{BASE}/api/auth/accept-invite", json={"token": tok, "password": PW}) as r:
                tokens.append((await r.json())["accessToken"])
        print(f"setup done: {USERS} users, 200 tasks", flush=True)
        end = time.monotonic() + SECONDS
        iterations = 0

        async def user(token):
            nonlocal iterations
            while time.monotonic() < end:
                b = await gql(s, token, 'query($p: UUID!) { tasks(first: 500, where: { projectId: { eq: $p } }) { nodes { id version stageId } } }', {"p": p["id"]}, "board")
                if b and b.get("errors"): errors["graphql"] += 1
                nodes = (b or {}).get("data", {}).get("tasks", {}).get("nodes", []) if b else []
                if nodes:
                    t = random.choice(nodes)
                    m = await gql(s, token, 'mutation($i: MoveTaskInput!) { moveTask(input: $i) { id } }', {"i": {"taskId": t["id"], "toStageId": random.choice(stages), "expectedVersion": t["version"]}}, "move")
                    code = ((m or {}).get("errors") or [{}])[0].get("extensions", {}).get("code") if m and m.get("errors") else None
                    if code == "CONFLICT": errors["conflict"] += 1
                    elif code in ("INVALID_TRANSITION", "WIP_LIMIT"): errors["rule"] += 1
                    elif code: errors["graphql"] += 1
                await gql(s, token, "query { dashboard { role metrics { key value } } }", op="dashboard")
                await gql(s, token, 'query { search(term: "task 1", limitPerKind: 5) { id } }', op="search")
                iterations += 1
                await asyncio.sleep(THINK * random.uniform(0.5, 1.5))

        t0 = time.monotonic()
        await asyncio.gather(*(user(t) for t in tokens))
        took = time.monotonic() - t0
        total = sum(len(v) for v in lat.values())
        print(f"\n{USERS} concurrent users for {took:.0f}s: {iterations} iterations, {total} requests, {total / took:.0f} req/s")
        print(f"{'operation':<10} {'count':>6} {'p50 ms':>8} {'p95 ms':>8} {'p99 ms':>8}")
        for k, v in lat.items():
            v = sorted(v)
            q = lambda f: v[min(len(v) - 1, int(f * len(v)))]
            print(f"{k:<10} {len(v):>6} {statistics.median(v):>8.0f} {q(.95):>8.0f} {q(.99):>8.0f}")
        print(f"errors: {errors}  status codes: {statuses}")

asyncio.run(main())
