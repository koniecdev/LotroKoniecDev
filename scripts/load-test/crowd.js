// The crowd of the load test (#716). run.sh starts it inside the closed network of the test stack. The
// two addresses are constants on purpose: this script must never run against staging or production.
//
// CROWD says what the crowd does:
//   download       CLIENTS players start at once, and each downloads the whole file
//   unchanged      the same, but each player has the file already and gets a 304
//   mix            ten translators work for 35 minutes while players come at two and four times the peak
// FIRST_PLAYER is the number of the first player, so no two runs share an address (five calls a minute).

import http from 'k6/http';
import { parseHTML } from 'k6/html';
import { Counter, Trend } from 'k6/metrics';
import { sleep } from 'k6';
import exec from 'k6/execution';

const SITE = 'https://app.lotro.test';
const TRANSLATION_API = 'https://tms.lotro.test';
const FILE_REL = 'translation-file';
// The API writes links only for a client that asks for them with this type.
const WITH_LINKS = 'application/vnd.dev-lotrokoniecdev.hateoas.json';
// The website compresses a page only for a browser on our own site (#1568). k6 unpacks it.
const AS_A_BROWSER = {
    headers: { 'Accept-Encoding': 'gzip, br', 'Sec-Fetch-Site': 'same-origin' },
    responseType: 'text',
};

const CROWD = __ENV.CROWD;
const CLIENTS = Number(__ENV.CLIENTS || 1);
const FIRST_PLAYER = Number(__ENV.FIRST_PLAYER || 0);
const RESULT = `/results/${__ENV.RESULT}`;

// The app's own limits: 10 s to the first answer, 10 s of silence inside the body, 10 minutes in all.
const LONGEST_WAIT_MS = 10_000;
const LONGEST_DOWNLOAD_MS = 600_000;

const TRANSLATORS = 10;
const SECONDS_BETWEEN_SIGN_INS = 25;
const PART_SECONDS = 8 * 60;
const SECONDS_BETWEEN_PARTS = 60;
const FIRST_PART_AT = 300;
const EDITOR_CHECKS = 15;
const LONGEST_EDITOR_MEDIAN_MS = 200;
// 500 players in 300 seconds.
const PLAYERS_PER_MINUTE_AT_THE_PEAK = 100;
// slowdown: how many times slower the server's CPU is than this one. Its peak is that many times bigger.
const PARTS = [
    { name: 'baseline1', slowdown: 0 },
    { name: 'peak2x', slowdown: 2 },
    { name: 'peak4x', slowdown: 4 },
    { name: 'baseline2', slowdown: 0 },
].map((part, index) => ({ ...part, startsAt: FIRST_PART_AT + index * (PART_SECONDS + SECONDS_BETWEEN_PARTS) }));
const ACTIONS = ['list', 'editor', 'save', 'approve'];
const SECONDS_BETWEEN_APPROVALS = Number(__ENV.SECONDS_BETWEEN_APPROVALS || 10);

const APPROVED_ROWS = Number(__ENV.APPROVED_ROWS || 0);
const WAITING_ROWS = Number(__ENV.WAITING_ROWS || 0);
const ROWS_PER_TRANSLATOR = 1000;

const playerParts = CROWD === 'mix' ? PARTS.filter(part => part.slowdown > 0) : [{ name: CROWD, slowdown: 1 }];
const players = Object.fromEntries(playerParts.map(part => [part.name, {
    started: new Counter(`${part.name}_started`),
    good: new Counter(`${part.name}_good`),
    unclear: new Counter(`${part.name}_unclear`),
    first: new Trend(`${part.name}_first`, true),
    whole: new Trend(`${part.name}_whole`, true),
}]));
const pages = CROWD !== 'mix' ? {} : Object.fromEntries(PARTS.flatMap(part => ACTIONS.map(action => [
    `${part.name}_${action}`,
    {
        time: new Trend(`${part.name}_${action}`, true),
        failed: new Counter(`${part.name}_${action}_failed`),
    },
])));

export const options = {
    discardResponseBodies: true,
    noCookiesReset: true,
    noVUConnectionReuse: true,
    summaryTrendStats: ['count', 'min', 'med', 'p(95)', 'p(99)', 'max'],
    scenarios: CROWD === 'mix' ? mixScenarios() : {
        players: {
            executor: 'per-vu-iterations',
            vus: CLIENTS,
            iterations: 1,
            maxDuration: '12m',
            exec: CROWD === 'download' ? 'downloadAtOnce' : 'askAgain',
        },
    },
};

function mixScenarios() {
    const last = PARTS[PARTS.length - 1];
    const scenarios = {
        translators: {
            executor: 'per-vu-iterations',
            vus: TRANSLATORS,
            iterations: 1,
            maxDuration: `${last.startsAt + PART_SECONDS + 60}s`,
            exec: 'translate',
        },
    };
    for (const part of playerParts) {
        scenarios[part.name] = {
            executor: 'constant-arrival-rate',
            rate: part.slowdown * PLAYERS_PER_MINUTE_AT_THE_PEAK,
            timeUnit: '1m',
            duration: `${PART_SECONDS}s`,
            startTime: `${part.startsAt}s`,
            preAllocatedVUs: 100,
            maxVUs: 2000,
            gracefulStop: `${SECONDS_BETWEEN_PARTS - 5}s`,
            exec: 'downloadInTheMix',
        };
    }
    return scenarios;
}

export function setup() {
    return { startedAt: Date.now() };
}

export function downloadAtOnce() {
    download(CROWD, 1, exec.scenario.iterationInTest + 1);
}

export function downloadInTheMix() {
    const index = playerParts.findIndex(part => part.name === exec.scenario.name);
    download(playerParts[index].name, playerParts[index].slowdown, index * 20_000 + exec.scenario.iterationInTest);
}

function download(part, slowdown, number) {
    const metrics = players[part];
    metrics.started.add(1);
    const startedAt = Date.now();
    const headers = playerHeaders(FIRST_PLAYER + number);
    const entry = fileAddress(headers);
    if (!entry.url) {
        return;
    }

    const file = http.get(entry.url, { headers, timeout: '11m', redirects: 0 });
    const first = Math.max(entry.first, untilTheFirstByte(file));
    const body = file.timings.receiving;
    metrics.first.add(first);
    metrics.whole.add(Date.now() - startedAt);

    // A body that was cut off has an error and no status.
    if (file.status !== 200 || file.error_code || first > LONGEST_WAIT_MS) {
        return;
    }

    if (first * slowdown <= LONGEST_WAIT_MS && body * slowdown <= LONGEST_WAIT_MS) {
        metrics.good.add(1);
    } else if (body * slowdown <= LONGEST_DOWNLOAD_MS) {
        metrics.unclear.add(1);
    }
}

export function askAgain() {
    const metrics = players[CROWD];
    metrics.started.add(1);
    const startedAt = Date.now();
    const headers = playerHeaders(FIRST_PLAYER + 1 + exec.scenario.iterationInTest);
    const entry = fileAddress(headers);
    if (!entry.url) {
        return;
    }

    const answer = http.get(entry.url, {
        headers: { ...headers, 'If-None-Match': `"${__ENV.FILE_HASH}"` }, responseType: 'text', redirects: 0,
    });
    const first = Math.max(entry.first, untilTheFirstByte(answer));
    metrics.first.add(first);
    metrics.whole.add(Date.now() - startedAt);
    if (answer.status === 304 && !answer.body && first <= LONGEST_WAIT_MS) {
        metrics.good.add(1);
    }
}

/** Each player is an address of its own, which the API believes only next to the caller key (ADR-0054). */
function playerHeaders(number) {
    return {
        'X-LOTRO-Frontend-Key': __ENV.FRONTEND_CALLER_KEY,
        'X-LOTRO-Client-Address': `198.${18 + (number >> 16)}.${(number >> 8) & 255}.${number & 255}`,
        'Accept-Encoding': 'gzip, br',
    };
}

/** Like the app, a player asks the API where the file is. */
function fileAddress(headers) {
    const answer = http.get(`${TRANSLATION_API}/`, {
        headers: { ...headers, Accept: WITH_LINKS }, responseType: 'text', redirects: 0,
    });
    const links = answer.status === 200 && answer.json('links') || [];
    const file = links.find(link => link.rel === FILE_REL);
    return { url: file && file.href, first: untilTheFirstByte(answer) };
}

/** `blocked` holds the connection and the TLS handshake already. */
function untilTheFirstByte(answer) {
    return answer.timings.blocked + answer.timings.sending + answer.timings.waiting;
}

export function translate(data) {
    const translator = exec.scenario.iterationInTest;
    const elapsed = () => (Date.now() - data.startedAt) / 1000;
    const lastPart = PARTS[PARTS.length - 1];

    sleep(translator * SECONDS_BETWEEN_SIGN_INS);
    signIn(translator);
    if (translator === 0) {
        checkTheEditorIsRealistic();
    }
    // Spread over 15 seconds, or all of them open the list at the same moment.
    sleep(Math.max(0, FIRST_PART_AT - elapsed()) + translator * 15 / TRANSLATORS);

    const approves = translator === TRANSLATORS - 1;
    for (let round = 0; elapsed() < lastPart.startsAt + PART_SECONDS; round++) {
        const startedAt = elapsed();
        const part = PARTS.find(candidate =>
            startedAt >= candidate.startsAt && startedAt < candidate.startsAt + PART_SECONDS);
        const record = part ? (action, time, worked) => count(part.name, action, time, worked) : () => {};
        if (approves) {
            approve(APPROVED_ROWS + 1 + round % WAITING_ROWS, record);
            sleep(Math.max(0, SECONDS_BETWEEN_APPROVALS - (elapsed() - startedAt)));
            continue;
        }

        // Three turns on one row: a look at the list, then the editor, then a save.
        const row = APPROVED_ROWS + WAITING_ROWS + 1 + translator * ROWS_PER_TRANSLATOR + Math.floor(round / 3);
        if (round % 3 === 0) {
            openList(record);
        } else if (round % 3 === 1) {
            openEditor(editorAddress(row), record);
        } else {
            save(row, round, record);
        }
        sleep(10 + Math.random() * 10);
    }
}

function count(part, action, time, worked) {
    const metrics = pages[`${part}_${action}`];
    // k6 gives 0 ms to a page that got no answer, and that would become the fastest view.
    if (time > 0) {
        metrics.time.add(time);
    }
    metrics.failed.add(worked ? 0 : 1);
}

/** A mix with a translator missing would still look like a good one, so every failure here ends the run. */
function signIn(translator) {
    const giveUp = reason => exec.test.abort(`Translator ${translator + 1} could not sign in: ${reason}`);
    const page = http.get(`${SITE}/auth/login`, AS_A_BROWSER);
    if (!page.body) {
        giveUp(`the sign-in page did not come (${page.status})`);
        return;
    }

    const fields = page.html('#login-form').serializeObject();
    fields.Email = __ENV.ADMIN_EMAIL;
    fields.Password = __ENV.ADMIN_PASSWORD;
    const answer = http.post(page.url, fields, AS_A_BROWSER);
    let worked = false;
    openList((_, __, listWorked) => { worked = listWorked; });
    const address = (answer.url || '').split('?')[0];
    if (!address.startsWith(SITE) || !worked) {
        giveUp(`they ended at '${address}' (${answer.status})`);
    }
}

function checkTheEditorIsRealistic() {
    const times = [];
    for (let view = 0; view < EDITOR_CHECKS; view++) {
        const row = APPROVED_ROWS + WAITING_ROWS + (TRANSLATORS + 1) * ROWS_PER_TRANSLATOR + view * ROWS_PER_TRANSLATOR;
        openEditor(editorAddress(row), (_, time, worked) => {
            times.push(worked ? time : Infinity);
        });
        sleep(1);
    }
    const median = times.sort((left, right) => left - right)[Math.floor(EDITOR_CHECKS / 2)];
    console.log(`Half of the editor pages open in under ${Math.round(median)} ms`);
    if (median > LONGEST_EDITOR_MEDIAN_MS) {
        exec.test.abort(`The editor takes ${Math.round(median)} ms with nobody else on the site, so the seed's text is not like the game's`);
    }
}

/** A page that could not load its data answers 200 too, so only its content says that it worked. */
function openList(record) {
    const page = http.get(`${SITE}/translations?page=${1 + Math.floor(Math.random() * 20)}`, AS_A_BROWSER);
    record('list', page.timings.duration, page.status === 200 && page.body.includes('class="data-table"'));
}

function editorAddress(row) {
    return `${SITE}/editor/01990000-0000-7000-8000-${row.toString(16).padStart(12, '0')}`;
}

function openEditor(address, record) {
    const page = http.get(address, AS_A_BROWSER);
    record('editor', page.timings.duration, page.status === 200 && page.body.includes('id="translated"'));
    return page;
}

function save(row, round, record) {
    const page = openEditor(editorAddress(row), record);
    const fields = formFields(page, 'save-translation');
    fields.DraftField = `Nowy tekst ${round} tego wiersza ${row}.`;
    fields.SaveAction = 'save-anyway';
    post('save', editorAddress(row), fields, 'saved=', record);
}

function approve(row, record) {
    const page = openEditor(editorAddress(row), record);
    const fields = formFields(page, 'approve-translation');
    fields.ProposalIdField = parseHTML(page.body || '').find('button[name=ProposalIdField]').first().attr('value');
    post('approve', editorAddress(row), fields, 'approved=', record);
}

function formFields(page, name) {
    return parseHTML(page.body || '').find(`input[name=_handler][value=${name}]`).closest('form').serializeObject();
}

function post(action, address, fields, flag, record) {
    const answer = http.post(address, fields, { ...AS_A_BROWSER, redirects: 0 });
    const location = answer.headers.Location || '';
    const worked = answer.status === 302 && location.includes(flag);
    record(action, answer.timings.duration, worked);
    if (worked) {
        openEditor(location.startsWith('http') ? location : `${SITE}${location}`, record);
    }
}

/** One line per part, which run.sh puts into the result tables, and the whole summary next to it. */
export function handleSummary(data) {
    const value = (metric, key) => data.metrics[metric] && data.metrics[metric].values[key] || 0;
    const times = metric => ['min', 'med', 'p(95)', 'p(99)', 'max'].map(key => Math.round(value(metric, key)));
    const playerLines = playerParts.map(part => {
        const planned = CROWD === 'mix' ? part.slowdown * PLAYERS_PER_MINUTE_AT_THE_PEAK * PART_SECONDS / 60 : CLIENTS;
        const good = value(`${part.name}_good`, 'count');
        const unclear = value(`${part.name}_unclear`, 'count');
        const bad = Math.max(planned, value(`${part.name}_started`, 'count')) - good - unclear;
        return [part.name, CROWD === 'mix' ? planned : CLIENTS, good, unclear, bad,
            ...times(`${part.name}_first`), ...times(`${part.name}_whole`)].join('\t');
    });
    const pageLines = Object.keys(pages).map(name =>
        [...name.split('_'), value(name, 'count'), value(`${name}_failed`, 'count'), ...times(name)].join('\t'));
    const startedAt = data.setup_data ? data.setup_data.startedAt / 1000 : 0;
    const partLines = CROWD !== 'mix' ? [] : PARTS.map(part =>
        [part.name, Math.round(startedAt + part.startsAt), Math.round(startedAt + part.startsAt + PART_SECONDS)].join('\t'));

    return {
        [`${RESULT}.json`]: JSON.stringify(data, null, 2),
        [`${RESULT}.players.tsv`]: playerLines.concat('').join('\n'),
        [`${RESULT}.received`]: `${value('data_received', 'count')}\n`,
        ...(CROWD === 'mix' ? {
            [`${RESULT}.pages.tsv`]: pageLines.concat('').join('\n'),
            [`${RESULT}.parts.tsv`]: partLines.concat('').join('\n'),
        } : {}),
    };
}
