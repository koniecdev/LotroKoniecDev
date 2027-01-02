#!/usr/bin/env bash
# Test suite for scripts/load-test/crowd.js (#716): how the k6 crowd counts a download, what a translator
# counts, when the mix stops, and the result files that run.sh reads.
#
# Node runs the real crowd.js here. Its five k6 modules are small stand-ins with a clock of their own, so no
# request leaves the computer and the 41 minutes of the mix pass at once.
#
# Without node (the container of run-script-checks.sh on Windows) it skips, but never in CI.
# pr-verify and CI run this with the other self-tests, all at the same time (#1622).
set -euo pipefail

# With CDPATH set, `cd` to a relative path may print the folder, and that text would end up here (#1048).
SCRIPTS_DIR="$(CDPATH='' cd -- "$(dirname "$0")/.." && pwd)"

if ! command -v node > /dev/null 2>&1; then
    if [ "${GITHUB_ACTIONS:-}" = true ]; then
        printf '✗ node not found in CI, and nothing else checks load-test/crowd.js.\n'
        exit 1
    fi
    printf 'i node not found: skipped the tests of load-test/crowd.js.\n'
    exit 0
fi

TMP_ROOT="$(mktemp -d)"
trap 'rm -rf "$TMP_ROOT"' EXIT
mkdir -p "$TMP_ROOT/node_modules/k6"
cp "$SCRIPTS_DIR/load-test/crowd.js" "$TMP_ROOT/crowd.mjs"

cat > "$TMP_ROOT/node_modules/k6/package.json" <<'JSON'
{
    "name": "k6",
    "type": "module",
    "exports": {
        ".": "./index.js", "./http": "./http.js", "./html": "./html.js", "./metrics": "./metrics.js",
        "./execution": "./execution.js"
    }
}
JSON
cat > "$TMP_ROOT/node_modules/k6/index.js" <<'JS'
export const sleep = seconds => { globalThis.k6.now += seconds * 1000; };
JS
cat > "$TMP_ROOT/node_modules/k6/http.js" <<'JS'
function send(method, url, fields, params) {
    const { k6 } = globalThis;
    k6.requests.push({ method, url, fields, params, at: k6.now });
    const answer = k6.answer(method, url, fields);
    k6.now += answer.timings.duration;
    return answer;
}
export default {
    get: (url, params) => send('GET', url, null, params),
    post: (url, fields, params) => send('POST', url, fields, params),
};
JS
cat > "$TMP_ROOT/node_modules/k6/html.js" <<'JS'
// Every form holds only its handler's name, and every button holds the id of one proposal.
export const parseHTML = () => ({
    find: selector => ({
        closest: () => ({ serializeObject: () => ({ _handler: /value=([^\]]+)/.exec(selector)[1] }) }),
        first: () => ({ attr: () => 'the-proposal' }),
    }),
});
JS
cat > "$TMP_ROOT/node_modules/k6/metrics.js" <<'JS'
export class Counter {
    constructor(name) { this.name = name; globalThis.k6.counts[name] = 0; }
    add(value) { globalThis.k6.counts[this.name] += value; }
}
export class Trend {
    constructor(name) { this.name = name; globalThis.k6.times[name] = []; }
    add(value) { globalThis.k6.times[this.name].push(value); }
}
JS
cat > "$TMP_ROOT/node_modules/k6/execution.js" <<'JS'
export default {
    get scenario() { return globalThis.k6.scenario; },
    test: { abort(reason) { throw new Error(`aborted: ${reason}`); } },
};
JS

cat > "$TMP_ROOT/crowd.tests.mjs" <<'JS'
import assert from 'node:assert/strict';
import { test } from 'node:test';

const SITE = 'https://app.lotro.test';
const SIGN_IN_PAGE = 'https://auth.lotro.test/login';
const FILE = 'https://tms.lotro.test/the-file';
const FILE_LINK = { rel: 'translation-file', href: FILE };
const START = 1_000_000_000;

let loads = 0;
console.log = () => {};
Date.now = () => globalThis.k6.now;
Math.random = () => 0.5;

// crowd.js reads its settings once, so each test loads a fresh copy. run.sh always sets all of them.
async function load(crowd, settings = {}) {
    globalThis.__ENV = {
        CROWD: crowd, CLIENTS: '100', FIRST_PLAYER: '0', RESULT: 'r', FILE_HASH: 'ABC', APPROVED_ROWS: '65000',
        WAITING_ROWS: '300', SECONDS_BETWEEN_APPROVALS: '30', FRONTEND_CALLER_KEY: 'the-key', ...settings,
    };
    globalThis.k6 = { now: START, requests: [], counts: {}, times: {}, scenario: { iterationInTest: 0 } };
    return import(`./crowd.mjs?${++loads}`);
}

function reply({
    status = 200, body = '', headers = {}, url = '', links, blocked = 0, waiting = 20, receiving = 0, error = 0,
} = {}) {
    return {
        status, body, headers, url, error_code: error,
        timings: { blocked, sending: 0, waiting, receiving, duration: waiting + receiving },
        // The real k6 throws here too when no answer came, and its body is null then.
        html: () => {
            if (body === null) {
                throw new Error('the body is null');
            }
            return { serializeObject: () => ({ token: 'the-token' }) };
        },
        json: () => {
            if (status !== 200) {
                throw new Error('the body is no JSON');
            }
            return links;
        },
    };
}

function api(file, root = {}) {
    return (_, url) => reply(url === FILE ? file : { links: [{ rel: 'self', href: 'https://x' }, FILE_LINK], ...root });
}

// The website: everything works, unless the test replaces an answer.
function site(replaced = () => undefined) {
    return (method, url, fields) => {
        const answer = replaced(method, url, fields);
        if (answer) {
            return reply(answer);
        }
        if (method === 'POST') {
            return reply(url === SIGN_IN_PAGE ? { url: `${SITE}/` }
                : fields._handler === 'save-translation'
                    ? { status: 302, headers: { Location: `${url.slice(SITE.length)}?saved=1` } }
                    : { status: 302, headers: { Location: `${url}?approved=1` } });
        }
        if (url === `${SITE}/auth/login`) {
            return reply({ url: SIGN_IN_PAGE, body: '<form id="login-form">' });
        }
        return reply({ body: url.includes('/editor/') ? '<textarea id="translated">' : '<table class="data-table">' });
    };
}

// What one translator does in a whole mix. The first one is number 0, and the last one only approves.
async function translate(translator, answer) {
    const crowd = await load('mix');
    k6.scenario = { iterationInTest: translator };
    k6.answer = answer;
    crowd.translate({ startedAt: START });
}

const secondsIn = request => (request.at - START) / 1000;
const workOf = requests => requests.filter(request => secondsIn(request) >= 300);
const named = requests => requests.map(request => `${request.method} ${request.url}`);

test('each crowd sends the right clients', async () => {
    const download = (await load('download')).options.scenarios;
    const unchanged = (await load('unchanged')).options.scenarios;
    const mix = (await load('mix')).options;
    const { translators, ...crowds } = mix.scenarios;

    assert.deepEqual([download.players.vus, download.players.exec], [100, 'downloadAtOnce']);
    assert.deepEqual([unchanged.players.vus, unchanged.players.exec], [100, 'askAgain']);
    assert.equal(translators.vus, 10);
    assert.deepEqual(
        Object.entries(crowds).map(([name, { rate, timeUnit, startTime, duration }]) =>
            [name, rate, timeUnit, startTime, duration]),
        [['peak2x', 200, '1m', '840s', '480s'], ['peak4x', 400, '1m', '1380s', '480s']]);
    // A player who takes over the connection of another one skips the TLS handshake.
    assert.equal(mix.noVUConnectionReuse, true);
});

// --- Who a player is ---------------------------------------------------------------------------------

// The address the API gets from one player. It allows five calls a minute for each.
async function addressOf(kind, number, firstPlayer = 0, part = kind) {
    const crowd = await load(kind === 'unchanged' ? 'unchanged' : part === kind ? 'download' : 'mix', { FIRST_PLAYER: `${firstPlayer}` });
    k6.scenario = { name: part, iterationInTest: number };
    k6.answer = api({ status: kind === 'unchanged' ? 304 : 200 });
    kind === 'unchanged' ? crowd.askAgain() : part === kind ? crowd.downloadAtOnce() : crowd.downloadInTheMix();

    const headers = k6.requests.map(request => request.params.headers);
    assert.deepEqual(headers.map(header => header['X-LOTRO-Frontend-Key']), ['the-key', 'the-key']);
    assert.deepEqual(headers.map(header => header['Accept-Encoding']), ['gzip, br', 'gzip, br']);
    assert.equal(headers[0]['X-LOTRO-Client-Address'], headers[1]['X-LOTRO-Client-Address']);
    // The app follows no redirect either.
    assert.deepEqual(k6.requests.map(request => request.params.redirects), [0, 0]);
    return headers[0]['X-LOTRO-Client-Address'];
}

test('every player has an address of their own, and sends the caller key and the compression with it', async () => {
    assert.equal(await addressOf('download', 0), '198.18.0.1');
    assert.equal(await addressOf('download', 254), '198.18.0.255');
    assert.equal(await addressOf('download', 255), '198.18.1.0');
    assert.equal(await addressOf('download', 0, 65_535), '198.19.0.0');
    assert.equal(await addressOf('unchanged', 0, 300), '198.18.1.45');
});

test('the two crowds of the mix share no address', async () => {
    const lastOfTheFirst = await addressOf('download', 1_600, 0, 'peak2x');
    const firstOfTheSecond = await addressOf('download', 0, 0, 'peak4x');

    assert.equal(lastOfTheFirst, '198.18.6.64');
    assert.equal(firstOfTheSecond, '198.18.78.32');
});

// --- How a download counts (README.md, rule 0) -------------------------------------------------------

const DOWNLOADS = [
    // name, part, file, answer with the links, good, unclear
    ['in time', 'download', { waiting: 9_000, receiving: 10_000 }, {}, 1, 0],
    ['with a body over 10 s', 'download', { receiving: 10_001 }, {}, 0, 1],
    ['with a body over 10 minutes', 'download', { receiving: 600_001 }, {}, 0, 0],
    ['with a first answer after 10 s', 'download', { waiting: 10_001 }, {}, 0, 0],
    ['after 10 s for the connection', 'download', {}, { blocked: 10_001 }, 0, 0],
    ['after a slow answer with the links', 'download', {}, { waiting: 10_001 }, 0, 0],
    ['that gets an error page', 'download', { status: 503 }, {}, 0, 0],
    ['that is cut off', 'download', { error: 1_211 }, {}, 0, 0],
    ['in time on a server 4 times slower', 'peak4x', { waiting: 2_500, receiving: 2_500 }, {}, 1, 0],
    ['with a late first answer on a slower server', 'peak4x', { waiting: 2_501 }, {}, 0, 1],
    ['with a slow body on a slower server', 'peak4x', { receiving: 2_501 }, {}, 0, 1],
    ['with a body over 10 minutes on a slower server', 'peak4x', { receiving: 150_001 }, {}, 0, 0],
];
for (const [name, part, file, root, good, unclear] of DOWNLOADS) {
    test(`a download ${name} is ${good ? 'good' : unclear ? 'unclear' : 'bad'}`, async () => {
        const crowd = await load(part === 'download' ? 'download' : 'mix');
        k6.scenario = { name: part, iterationInTest: 0 };
        k6.answer = api(file, root);
        part === 'download' ? crowd.downloadAtOnce() : crowd.downloadInTheMix();

        assert.deepEqual(['started', 'good', 'unclear'].map(name => k6.counts[`${part}_${name}`]), [1, good, unclear]);
    });
}

const SECOND_ASKS = [
    ['a 304 in time', { status: 304 }, 1],
    ['the whole file again', { body: 'the file' }, 0],
    ['a 304 with a body', { status: 304, body: 'the file' }, 0],
    ['a 304 after 10 s', { status: 304, waiting: 10_001 }, 0],
];
for (const [name, file, good] of SECOND_ASKS) {
    test(`a player who has the file and gets ${name} is ${good ? 'good' : 'bad'}`, async () => {
        const crowd = await load('unchanged');
        k6.answer = api(file);
        crowd.askAgain();

        assert.equal(k6.requests[1].params.headers['If-None-Match'], '"ABC"');
        assert.deepEqual([k6.counts.unchanged_started, k6.counts.unchanged_good], [1, good]);
    });
}

const ROOTS_WITHOUT_THE_FILE = [
    ['is an error page', { status: 503 }],
    ['has no links', { links: undefined }],
    ['has no link to the file', { links: [{ rel: 'self', href: 'https://x' }] }],
];
for (const [name, root] of ROOTS_WITHOUT_THE_FILE) {
    test(`a player whose first answer ${name} is bad and asks for nothing more`, async () => {
        for (const [kind, action] of [['download', 'downloadAtOnce'], ['unchanged', 'askAgain']]) {
            const crowd = await load(kind);
            k6.answer = api({ status: kind === 'download' ? 200 : 304 }, root);
            crowd[action]();

            assert.equal(k6.requests.length, 1);
            assert.deepEqual([k6.counts[`${kind}_started`], k6.counts[`${kind}_good`]], [1, 0]);
        }
    });
}

test('a download writes down the first byte with the connection, and the time of both requests', async () => {
    const crowd = await load('download');
    k6.scenario = { name: 'download', iterationInTest: 0 };
    k6.answer = api({ waiting: 300, receiving: 4_000 }, { blocked: 700, waiting: 50 });
    crowd.downloadAtOnce();

    assert.deepEqual(k6.times.download_first, [750]);
    assert.deepEqual(k6.times.download_whole, [4_350]);
});

test('a player who has the file writes down the same two times', async () => {
    const crowd = await load('unchanged');
    k6.answer = api({ status: 304, waiting: 300 }, { blocked: 700, waiting: 50 });
    crowd.askAgain();

    assert.deepEqual(k6.times.unchanged_first, [750]);
    assert.deepEqual(k6.times.unchanged_whole, [350]);
});

// --- What a translator does --------------------------------------------------------------------------

test('a translator opens the list, opens a row, saves it, and counts that in the part it started in', async () => {
    await translate(3, site());

    const row = `${SITE}/editor/01990000-0000-7000-8000-000000010acd`;
    assert.deepEqual(named(workOf(k6.requests).slice(0, 5)), [
        `GET ${SITE}/translations?page=11`, `GET ${row}`, `GET ${row}`, `POST ${row}`, `GET ${row}?saved=1`]);
    const lists = k6.requests.filter(request => request.url.includes('/translations?')).map(secondsIn);
    assert.ok(lists.some(at => at >= 780 && at < 840 || at >= 1320 && at < 1380 || at >= 1860 && at < 1920));
    assert.deepEqual(
        ['baseline1', 'peak2x', 'peak4x', 'baseline2'].map(part => k6.times[`${part}_list`].length),
        [300, 840, 1380, 1920].map(start => lists.filter(at => at >= start && at < start + 480).length));
    assert.equal(k6.counts.baseline1_list_failed + k6.counts.baseline1_editor_failed + k6.counts.baseline1_save_failed, 0);
});

test('a translator asks for every page as a browser does', async () => {
    await translate(3, site());

    assert.deepEqual(
        [...new Set(k6.requests.map(({ method, params }) =>
            `${method} ${params.headers['Accept-Encoding']} ${params.headers['Sec-Fetch-Site']} ${params.responseType}`))].sort(),
        ['GET gzip, br same-origin text', 'POST gzip, br same-origin text']);
});

test('a save reads the answer to the save itself, not the page after the redirect', async () => {
    await translate(3, site());

    const saves = k6.requests.filter(({ method, url }) => method === 'POST' && url.includes('/editor/'));
    assert.deepEqual([...new Set(saves.map(({ params }) => params.redirects))], [0]);
});

test('the translators start one after another', async () => {
    const starts = [];
    for (const translator of [0, 3, 9]) {
        await translate(translator, site());
        starts.push(Math.round(secondsIn(workOf(k6.requests)[0]) * 10) / 10);
    }

    assert.deepEqual(starts, [300, 304.5, 313.5]);
});

test('the last translator only approves, in the pace of the setting', async () => {
    await translate(9, site());

    const work = workOf(k6.requests);
    const first = `${SITE}/editor/01990000-0000-7000-8000-00000000fde9`;
    assert.deepEqual(named(work.slice(0, 4)), [
        `GET ${first}`, `POST ${first}`, `GET ${first}?approved=1`, `GET ${first.slice(0, -1)}a`]);
    assert.deepEqual(work[1].fields, { _handler: 'approve-translation', ProposalIdField: 'the-proposal' });
    assert.equal(Math.round((work[3].at - work[0].at) / 1000), 30);
    assert.deepEqual([k6.times.baseline1_approve.length, k6.counts.baseline1_approve_failed], [16, 0]);
});

test('the time of a page counts up to its last byte', async () => {
    // The list sends a first frame at once and its data later.
    await translate(3, site((method, url) => method === 'POST' || k6.now < START + 300_000 ? undefined
        : { body: url.includes('/editor/') ? '<textarea id="translated">' : '<table class="data-table">', receiving: 500 }));

    assert.deepEqual([...new Set(k6.times.baseline1_list)], [520]);
    assert.deepEqual([...new Set(k6.times.baseline1_editor)], [520]);
});

test('a page without its data, and a save that changes nothing, count as failed', async () => {
    await translate(3, site((method, url) => k6.now < START + 300_000 ? undefined
        : method === 'POST' ? { status: 302, headers: { Location: url.slice(SITE.length) } }
            : { body: '<p>The data did not load' }));

    for (const action of ['list', 'editor', 'save']) {
        assert.ok(k6.times[`baseline1_${action}`].length > 0);
        assert.equal(k6.counts[`baseline1_${action}_failed`], k6.times[`baseline1_${action}`].length);
    }
});

test('a save that gets an error counts as failed, and the translator goes on', async () => {
    await translate(3, site((method, url) => method === 'POST' && url !== SIGN_IN_PAGE ? { status: 500 } : undefined));

    assert.ok(k6.times.baseline2_save.length > 0);
    assert.equal(k6.counts.baseline2_save_failed, k6.times.baseline2_save.length);
    assert.ok(!k6.requests.some(request => request.url === SITE));
});

test('a page that got no answer counts as failed, and gives no time', async () => {
    let views = 0;
    await translate(3, site((_, url) => k6.now >= START + 300_000 && url.includes('/editor/') && views++ === 0
        ? { status: 0, body: null, waiting: 0 } : undefined));

    assert.equal(k6.counts.baseline1_editor_failed, 1);
    assert.equal(Math.min(...k6.times.baseline1_editor), 20);
});

const BAD_STARTS = [
    ['the sign-in page does not come for a translator', 3,
        (_, url) => url === `${SITE}/auth/login` ? { status: 0, body: null } : undefined, /aborted: Translator 4 could not sign in/],
    ['the sign-in server keeps a translator', 3,
        (_, url) => url === SIGN_IN_PAGE ? { url: `${SIGN_IN_PAGE}?error=1` } : undefined, /aborted: Translator 4 could not sign in/],
    ['the list stays closed for a translator', 3,
        (_, url) => url.includes('/translations') ? { body: '<h1>Sign in' } : undefined, /aborted: Translator 4 could not sign in/],
    ['the editor is slow with nobody else on the site', 0,
        (_, url) => url.includes('/editor/') ? { body: '<textarea id="translated">', waiting: 201 } : undefined, /aborted: The editor takes 201 ms/],
    ['the editor fails fast with nobody else on the site', 0,
        (_, url) => url.includes('/editor/') ? { status: 500, waiting: 5 } : undefined, /aborted: The editor takes Infinity ms/],
];
for (const [name, translator, replaced, message] of BAD_STARTS) {
    test(`the mix stops before its first part when ${name}`, async () => {
        await assert.rejects(translate(translator, site(replaced)), message);
        assert.ok(k6.now < START + 300_000);
    });
}

// --- The result files --------------------------------------------------------------------------------

const TIMES = { min: 1.4, med: 2, 'p(95)': 3, 'p(99)': 4, max: 5 };
const counts = metrics => Object.fromEntries(Object.entries(metrics).map(([name, count]) => [name, { values: { count } }]));

test('a step writes one line of numbers and the bytes, and no files of the mix', async () => {
    const files = (await load('download')).handleSummary({ metrics: {
        ...counts({ download_started: 100, download_good: 97, download_unclear: 1, data_received: 12345 }),
        download_first: { values: TIMES }, download_whole: { values: { ...TIMES, max: 50 } } } });

    assert.deepEqual(Object.keys(files), ['/results/r.json', '/results/r.players.tsv', '/results/r.received']);
    assert.equal(files['/results/r.players.tsv'], 'download\t100\t97\t1\t2\t1\t2\t3\t4\t5\t1\t2\t3\t4\t50\n');
    assert.equal(files['/results/r.received'], '12345\n');
});

test('k6 gives a long download its time, and the summary every number of the result files', async () => {
    const { options, downloadAtOnce } = await load('download');
    k6.answer = api({});
    downloadAtOnce();

    // The app waits 10 minutes for the file. Without its own limit, k6 cuts a request off after one.
    assert.equal(k6.requests[1].params.timeout, '11m');
    assert.equal(options.scenarios.players.maxDuration, '12m');
    // k6 leaves out a number that is not in this list, and the result files would show 0.
    assert.deepEqual(options.summaryTrendStats, ['count', 'min', 'med', 'p(95)', 'p(99)', 'max']);
});

test('a step where nobody got the file counts every client as bad', async () => {
    // k6 leaves out a metric that got no value.
    const files = (await load('download')).handleSummary({ metrics: counts({ download_started: 100 }) });

    assert.equal(files['/results/r.players.tsv'], `download\t100\t0\t0\t100${'\t0'.repeat(10)}\n`);
});

test('the mix counts a player that k6 did not start as bad, and writes its pages and the times of its parts', async () => {
    const files = (await load('mix', { CLIENTS: '50000' })).handleSummary({ setup_data: { startedAt: 1_000_000 }, metrics: {
        ...counts({ peak2x_started: 1590, peak2x_good: 1580, peak4x_started: 3201, peak4x_good: 3201, baseline1_list_failed: 2 }),
        baseline1_list: { values: { ...TIMES, count: 7 } } } });

    const zeros = '\t0'.repeat(10);
    assert.equal(files['/results/r.players.tsv'], `peak2x\t1600\t1580\t0\t20${zeros}\npeak4x\t3200\t3201\t0\t0${zeros}\n`);
    const pages = files['/results/r.pages.tsv'].trimEnd().split('\n');
    assert.deepEqual([pages.length, pages[0]], [16, 'baseline1\tlist\t7\t2\t1\t2\t3\t4\t5']);
    assert.equal(files['/results/r.parts.tsv'],
        'baseline1\t1300\t1780\npeak2x\t1840\t2320\npeak4x\t2380\t2860\nbaseline2\t2920\t3400\n');
});
JS

cd "$TMP_ROOT"
node crowd.tests.mjs
printf '\nload-test-crowd.tests.sh: all cases passed\n'
