// k6 load test for CREO SPACE: board reads, drag-and-drop moves, dashboard and search, as many concurrent managers.
//
//   k6 run -e BASE=https://space.example.com -e USERS=50 -e DURATION=3m deploy/loadtest/board-load.js
//
// Run it against a STAGING copy, never production: setup() creates a throwaway workspace with USERS managers and
// 200 tasks. The server's sign-in rate limit is per IP (RateLimits:AuthPerMinute, default 20), so set
// RateLimits__AuthPerMinute=1000 on the staging API while the test signs its users in, then put it back.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend, Rate } from 'k6/metrics';

const BASE = __ENV.BASE || 'http://localhost:5199';
const USERS = parseInt(__ENV.USERS || '50');
const PASSWORD = 'LoadTest!Passw0rd';

export const options = {
  setupTimeout: '5m',
  scenarios: { board: { executor: 'constant-vus', vus: USERS, duration: __ENV.DURATION || '3m' } },
  thresholds: {
    'http_req_failed': ['rate<0.01'],
    'op_board': ['p(95)<800'],
    'op_move': ['p(95)<500'],
    'op_dashboard': ['p(95)<800'],
    'op_search': ['p(95)<500'],
  },
};

const tBoard = new Trend('op_board', true), tMove = new Trend('op_move', true), tDash = new Trend('op_dashboard', true), tSearch = new Trend('op_search', true);
const conflicts = new Rate('move_conflicts');
const json = (token) => ({ headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) } });
const gql = (token, query, variables) => http.post(`${BASE}/graphql`, JSON.stringify({ query, variables }), json(token));

export function setup() {
  const stamp = Date.now();
  const owner = http.post(`${BASE}/api/auth/register`, JSON.stringify({
    organisationName: `Load ${stamp}`, displayName: 'Load Owner', email: `owner-${stamp}@load.test`, password: PASSWORD,
  }), json()).json();
  const p = gql(owner.accessToken, 'mutation { createProject(input: { name: "Load board", key: "LOAD" }) { id workflowId } }').json('data.createProject');
  const wf = gql(owner.accessToken, 'query { workflows { id stages { id } } }').json('data.workflows').find((w) => w.id === p.workflowId);
  for (let i = 0; i < 200; i++) gql(owner.accessToken, 'mutation($p: UUID!, $t: String!) { createTask(input: { projectId: $p, title: $t }) { id } }', { p: p.id, t: `Task ${i}` });
  const tokens = [];
  for (let i = 0; i < USERS; i++) {
    const link = gql(owner.accessToken, 'mutation($e: String!) { inviteMember(input: { email: $e, displayName: "Load user", tier: MANAGER, sendEmail: false }) { link } }',
      { e: `u${i}-${stamp}@load.test` }).json('data.inviteMember.link');
    const token = decodeURIComponent(link.split('token=')[1]);
    tokens.push(http.post(`${BASE}/api/auth/accept-invite`, JSON.stringify({ token, password: PASSWORD, displayName: `User ${i}` }), json()).json('accessToken'));
  }
  return { tokens, projectId: p.id, stages: wf.stages.map((s) => s.id) };
}

export default function (data) {
  const token = data.tokens[(__VU - 1) % data.tokens.length];
  let r = gql(token, 'query($p: UUID!) { tasks(first: 500, where: { projectId: { eq: $p } }) { nodes { id version stageId } } }', { p: data.projectId });
  tBoard.add(r.timings.duration);
  check(r, { 'board ok': (x) => x.status === 200 && !x.json('errors') });
  const tasks = r.json('data.tasks.nodes') || [];
  if (tasks.length) {
    const t = tasks[Math.floor(Math.random() * tasks.length)];
    const to = data.stages[Math.floor(Math.random() * Math.min(4, data.stages.length))];
    r = gql(token, 'mutation($i: MoveTaskInput!) { moveTask(input: $i) { id } }', { i: { taskId: t.id, toStageId: to, expectedVersion: t.version } });
    tMove.add(r.timings.duration);
    const code = (r.json('errors') || [])[0]?.extensions?.code;
    conflicts.add(code === 'CONFLICT');
    check(r, { 'move ok or expected rule': () => r.status === 200 && (!code || ['CONFLICT', 'INVALID_TRANSITION', 'WIP_LIMIT'].includes(code)) });
  }
  r = gql(token, 'query { dashboard { role metrics { key value } } }');
  tDash.add(r.timings.duration);
  r = gql(token, 'query { search(term: "task 1", limitPerKind: 5) { id } }');
  tSearch.add(r.timings.duration);
  sleep(0.5 + Math.random()); // think time between a person's actions
}
