import assert from 'node:assert/strict';
import { test } from 'node:test';

import { decodeFrame, decodePairingCode, decodeSavedComputer, requestPairing } from '../src/protocol.ts';
import { number, boostLimitRows, gpuConnectorPower, gpuDeviceGroups, gpuStatusRows, groupMetrics, hardwareTabGroups, metricLabel, formatReading, pinCurrentSummary, pinPanelSources, pinWarningLimit, powerConnectorGroups, wireViewFaults } from '../src/metrics.ts';
import { destinations, localProbeTimeout, localSwitchAddress, retryDelay, selectConnectionIssue, sessionResult } from '../src/connection.ts';
import { decodeIncident, decodeIncidentPage, warningNotificationIncident } from '../src/incidentProtocol.ts';
import {
  allowsWarning, decodeDisplayPreferences, decodeNotificationPreferences, defaultDisplayPreferences, homePanelKey, moveHomePanel,
  warningCategories, warningCategory,
} from '../src/mobilePreferences.ts';
import { decodeAppearance, defaultAppearance, schemes, selectedPalette, themeColors } from '../src/appearance.ts';
import { hexToHsv, hsvToHex } from '../src/colorValues.ts';
import { homeDropIndex } from '../src/homeDropTarget.ts';
import { WarningEvents } from '../src/warningEvents.ts';

import { demoAlerts, demoFrame, triggerDemoAlert, clearDemoAlerts } from '../src/demoTelemetry.ts';

const now = Date.now();

test('opens only a valid warning or Safeguard+ incident carried by a notification', () => {
  const data = { screen: 'warnings', kind: 'warning', incidentId: '08B8CD72-E449-43DD-A959-8418DC239F51' };
  assert.deepEqual(warningNotificationIncident(data), { id: data.incidentId.toLowerCase(), kind: 'warning' });
  assert.equal(warningNotificationIncident({ ...data, incidentId: '/session' }), null);
  assert.deepEqual(warningNotificationIncident({ ...data, kind: 'safeguard' }), { id: data.incidentId.toLowerCase(), kind: 'safeguard' });
  assert.equal(warningNotificationIncident({ screen: 'warnings' }), null);
});
const invite = {
  schemaVersion: 1,
  localAddress: 'https://192.168.1.30:59275/',
  remoteAddress: 'https://rtxlens-test.ddns.net:59275/',
  publicKeyFingerprint: 'A'.repeat(64),
  secret: 'b'.repeat(43),
  expiresAt: new Date(now + 300000).toISOString(),
};

test('accepts the desktop invite and normalizes its addresses and fingerprint', () => {
  const code = decodePairingCode(JSON.stringify(invite), now);
  assert.equal(code.localAddress, 'https://192.168.1.30:59275');
  assert.equal(code.remoteAddress, 'https://rtxlens-test.ddns.net:59275');
  assert.equal(code.publicKeyFingerprint, 'a'.repeat(64));
});

test('rejects an expired code and unsafe or ambiguous endpoint syntax', () => {
  assert.throws(() => decodePairingCode(JSON.stringify(invite), now + 300001), /expired/);

  for (const remoteAddress of ['http://example.net:59275', 'https://name@evil.net:59275', 'https://example.net:59275/admin']) {
    assert.throws(() => decodePairingCode(JSON.stringify({ ...invite, remoteAddress }), now), /invalid/);
  }

  assert.throws(() => decodePairingCode(JSON.stringify({ ...invite, localAddress: 'https://256.1.1.2:59275' }), now), /invalid/);
});

test('pairs with the approved claim and restores the saved device credential', async () => {
  const code = decodePairingCode(JSON.stringify(invite), now);
  const paths = [];
  const id = '12345678-1234-1234-1234-123456789abc';
  const token = 'a'.repeat(32) + '.' + 'd'.repeat(43);
  const computer = await requestPairing(code, 'Test phone', async (path, json) => {
    paths.push(path);
    const payload = JSON.parse(json);
    if (path === '/pairing') {
      assert.equal(payload.invite, code.secret);
      return { status: 200, body: JSON.stringify({ id, secret: 'c'.repeat(43) }) };
    }
    assert.equal(payload.id, id);
    return { status: 200, body: JSON.stringify({ token }) };
  }, () => {}, new AbortController().signal);

  assert.deepEqual(paths, ['/pairing', '/pairing/complete']);
  assert.deepEqual(decodeSavedComputer(JSON.stringify(computer)), computer);
  assert.equal(decodeSavedComputer(JSON.stringify({ ...computer, token: 'invalid' })), null);
});

test('decodes a versioned frame and ignores malformed readings', () => {
  const sensor = {
    identity: {
      key: 'power', pluginId: 'wireview-pro2', deviceId: 'wireview-1', connectorId: null, component: 'GpuConnector', metric: 'Power', channel: 1,
    },
    unit: 'Watts',
    value: 120,
    quality: 'Valid',
  };
  const warnings = [{
    title: 'Current imbalance', phase: 'Active', episodeId: 'episode', pluginId: 'wireview-pro2', icon: 'imbalance',
    detail: 'Pin 2 exceeded the current limit', startedAt: new Date().toISOString(), notificationSequence: 1,
  }];
  const frame = {
    schemaVersion: 1, sequence: 1, timestamp: new Date().toISOString(), sensors: [sensor, {}], warnings: { states: warnings },
  };
  assert.deepEqual(decodeFrame(JSON.stringify(frame))?.sensors, [sensor]);
  assert.deepEqual(decodeFrame(JSON.stringify(frame))?.warnings, warnings);
  const wholeGpu = { ...sensor, identity: { ...sensor.identity, channel: null } };
  assert.deepEqual(decodeFrame(JSON.stringify({ ...frame, sensors: [wholeGpu] }))?.sensors, [wholeGpu]);
  assert.equal(decodeFrame(JSON.stringify({ ...frame, schemaVersion: 2 })), null);
});

test('GPU status shows reported clocks together and pairs fan readings by channel', () => {
  const sensor = (component, metric, channel, unit, value) => ({
    identity: { key: `${component}/${metric}/${channel}`, pluginId: 'generic-nvidia',
      deviceId: 'gpu-1', connectorId: null, component, metric, channel },
    unit, value, quality: value === null ? 'Unavailable' : 'Valid',
  });
  const clock = (component, value) => sensor(component, 'Clock', null, 'Megahertz', value);
  const speed = (channel, rpm) => sensor('GpuFan', 'FanSpeed', channel, 'Rpm', rpm);
  const duty = (channel, percent) => sensor('GpuFan', 'FanDuty', channel, 'Percent', percent);
  const display = readings => gpuStatusRows(readings).map(({ reading, label, value }) =>
    [label ?? metricLabel(reading), value ?? formatReading(reading)]);
  assert.deepEqual(display([
    duty(2, 35), clock('GpuSystem', 800), speed(1, 0), clock('GpuMemory', 405),
    duty(1, 0), speed(2, 620), clock('GpuCrossbar', 700), clock('GpuCore', 225),
  ]), [
    ['Core clock', '225 MHz'], ['Memory clock', '405 MHz'], ['Crossbar clock', '700 MHz'],
    ['System clock', '800 MHz'], ['Fan 1', '0 RPM (0%)'], ['Fan 2', '620 RPM (35%)'],
  ]);
  assert.deepEqual(display([clock('GpuSystem', null), speed(2, 475), duty(2, null), duty(4, 30)]),
    [['System clock', 'Unavailable'], ['Fan 2', '475 RPM'], ['Fan 4', '30% duty']]);
  assert.deepEqual(display([]), []);
});

test('merges Astral and NVIDIA on the same adapter and keeps other adapters independent', () => {
  const reading = (pluginId, deviceId, component, metric, value, channel = null) => ({
    identity: { pluginId, deviceId, component, metric, channel, connectorId: null, key: [pluginId, deviceId, component, metric, channel].join('/') },
    unit: 'Count', value, quality: value == null ? 'Unavailable' : 'Valid',
  });
  const board = reading('asus-astral', 'card1', 'GpuBoard', 'Power', 418);
  const core = reading('generic-nvidia', 'card1', 'GpuCore', 'Clock', 1140);
  const astralClock = reading('asus-astral', 'card1', 'GpuCore', 'Clock', 1100);
  const astralFan = reading('asus-astral', 'card1', 'GpuFan', 'FanSpeed', 0, 1);
  const missingFan = reading('generic-nvidia', 'card1', 'GpuFan', 'FanSpeed', null, 1);
  const second = reading('generic-nvidia', 'card2', 'GpuCore', 'Clock', 1900);
  for (const sensors of [[board, astralFan, missingFan, astralClock, core, second], [second, core, astralClock, missingFan, astralFan, board]]) {
    const groups = gpuDeviceGroups(sensors);
    assert.equal(groups.length, 2);
    const merged = groups.find(g => g.readings.includes(board));
    assert.equal(merged.source, 'generic-nvidia');
    assert.deepEqual(new Set(merged.readings), new Set([core, astralFan, board]));
    assert.deepEqual(groups.find(g => g !== merged).readings, [second]);
  }
  assert.deepEqual(gpuDeviceGroups([board])[0].readings, [board]);
  const wire = reading('wireview-pro2', 'meter', 'GpuConnector', 'Power', 401);
  const local = reading('asus-astral', 'card1', 'GpuConnector', 'Power', 403);
  const sensors = [wire, local, board, second];
  assert.equal(gpuConnectorPower(sensors, wire.identity.key, 'card1', true), wire);
  assert.equal(gpuConnectorPower(sensors, wire.identity.key, 'card1', false), undefined);
  assert.equal(gpuConnectorPower(sensors, local.identity.key, 'card2', false), undefined);
  assert.equal(gpuConnectorPower(sensors, undefined, 'card1', true), local);
  assert.equal(gpuConnectorPower(sensors, null, 'card1', true), undefined);
});

test('groups thousands only when enabled and retains the locale decimal separator', () => {
  assert.equal(decodeDisplayPreferences('{}').useGrouping, false);
  assert.equal(decodeDisplayPreferences('{"useGrouping":true}').useGrouping, true);
  assert.equal(number(17500.5, 1, false, 'de-DE'), '17500,5');
  assert.equal(number(17500.5, 1, true, 'de-DE'), '17.500,5');
  assert.equal(number(17500.5, 1, true, 'en-US'), '17,500.5');
});

test('orders available Power and GPU source tabs independently of telemetry arrival order', () => {
  const expected = ['wireview-pro2', 'asus-astral', 'msi-psu', 'generic-nvidia', 'extra-source'];
  for (const [page, component] of [['power', 'GpuConnector'], ['gpu', 'GpuCore']]) {
    const readings = expected.toReversed().map(pluginId => ({
      identity: { pluginId, deviceId: pluginId, component }, quality: 'Valid', value: 1,
    }));
    const sources = sensors => hardwareTabGroups(sensors, page).map(group => group.source);
    assert.deepEqual(sources(readings), expected);
    assert.deepEqual(sources(readings.filter(r => r.identity.pluginId !== 'asus-astral')), expected.filter(id => id !== 'asus-astral'));
  }
});

test('hides NVIDIA Power only when Astral covers the valid readings on the same GPU connector', () => {
  const reading = (pluginId, metric, value, deviceId = 'gpu1', channel = 1) => ({
    identity: { pluginId, deviceId, component: 'GpuConnector', metric, channel, connectorId: null },
    quality: value === null ? 'Unavailable' : 'Valid', value,
  });
  const nvidia = reading('generic-nvidia', 'Power', 320);
  const astral = reading('asus-astral', 'Power', 321);
  const sources = (...readings) => hardwareTabGroups(readings, 'power').map(g => g.source);
  assert.deepEqual(sources(nvidia, astral), ['asus-astral']);
  assert.deepEqual(sources(nvidia), ['generic-nvidia']);
  for (const extra of [reading('generic-nvidia', 'Voltage', 12), reading('generic-nvidia', 'Power', 275, 'gpu2'),
    reading('generic-nvidia', 'Power', 160, 'gpu1', 2)]) {
    assert.deepEqual(sources(astral, nvidia, extra), ['asus-astral', 'generic-nvidia']);
  }
  assert.deepEqual(sources(nvidia, reading('asus-astral', 'Voltage', 12), reading('asus-astral', 'Power', null)),
    ['asus-astral', 'generic-nvidia']);
});

test('keeps pin measurements from different devices and PSU connectors distinguishable', () => {
  const pin = (deviceId, connectorId, channel) => ({
    identity: { key: `${deviceId}/${connectorId}/${channel}`, pluginId: 'msi-psu', deviceId, connectorId,
      component: 'PsuPin', metric: 'Current', channel },
    unit: 'Amperes', value: 4.1, quality: 'Valid',
  });
  const first = pin('first', '1', 1);
  const second = pin('first', '2', 1);
  const groups = groupMetrics([first, second, pin('second', '1', 1)], 'power');
  assert.equal(groups.length, 2);
  assert.deepEqual(groups[0].readings.map(reading => reading.identity.connectorId), ['1', '2']);
  assert.deepEqual(groupMetrics([first], 'gpu'), []);
  assert.equal(formatReading({ ...first, value: 4 }), '4 A');
  assert.equal(metricLabel({ ...first, identity: { ...first.identity, component: 'GpuFan', metric: 'FanSpeed', channel: 2 } }), 'Fan 2');
});

test('uses the service notification sequence and deduplicates simulation warnings independently', () => {
  const events = new WarningEvents();
  const startedAt = new Date().toISOString();
  const warning = { episodeId: 'episode', title: 'Real warning', detail: 'detail', phase: 'Active', notificationSequence: 1 };
  const simulation = { id: 'test', title: 'Test warning', detail: 'detail', startedAt };
  const frame = (sequence, notificationsEnabled, notificationSequence) => decodeFrame(JSON.stringify({
    schemaVersion: 1, sequence, timestamp: startedAt, sensors: [], simulationWarnings: [simulation, {}],
    warnings: { instanceId: 'service', notificationsEnabled, states: [{ ...warning, notificationSequence }] },
  }));

  assert.deepEqual(events.receive(frame(1, false, 1)), [{ title: 'Test warning', detail: 'detail', simulation: true }]);
  assert.deepEqual(events.receive(frame(2, true, 1)), []);
  assert.deepEqual(events.receive(frame(3, true, 2)), [{ title: 'Real warning', detail: 'detail', simulation: false, category: warningCategories.other }]);
  assert.deepEqual(events.receive(frame(4, true, 2)), []);
});

test('keeps default Home cards and restores custom selections including an empty dashboard', () => {
  assert.deepEqual(decodeDisplayPreferences('{"layoutVersion":2,"homePanels":[]}').homePanels, []);
  assert.deepEqual(decodeDisplayPreferences('{}'), defaultDisplayPreferences);
  assert.deepEqual(decodeDisplayPreferences('{"visibleHomeCards":[],"hideIdleMsiConnectors":true}'), {
    homePanels: [{ kind: 'metric', id: 'status' }], hideIdleMsiConnectors: true, useGrouping: false, showPinHeadroom: true,
  });
  assert.deepEqual(decodeDisplayPreferences('{"visibleHomeCards":["activeWarnings","coreTemperature","missing","activeWarnings"]}'), {
    homePanels: [{ kind: 'metric', id: 'status' }, { kind: 'metric', id: 'coreTemperature' }, { kind: 'metric', id: 'activeWarnings' }], hideIdleMsiConnectors: false, useGrouping: false, showPinHeadroom: true,
  });
});

test('restores the saved pin headroom preference and defaults existing installations to on', () => {
  assert.equal(decodeDisplayPreferences('{}').showPinHeadroom, true);
  assert.equal(decodeDisplayPreferences('{"showPinHeadroom":false}').showPinHeadroom, false);
});

test('restores reordered metric and pin panels even when the pin source is unavailable', () => {
  const pin = { kind: 'pins', pluginId: 'msi-psu', deviceId: 'psu1', connectorId: '2' };
  const panels = [
    { kind: 'metric', id: 'gpuUsage' }, pin, { kind: 'metric', id: 'activeWarnings' },
  ];
  const reordered = moveHomePanel(panels, 1, 0);
  assert.deepEqual(reordered, [pin, panels[0], panels[2]]);
  assert.deepEqual(moveHomePanel(reordered, 1, 2), [pin, panels[2], panels[0]]);
  assert.deepEqual(moveHomePanel(reordered, 0, -1), reordered);
  assert.deepEqual(moveHomePanel(reordered, 2, 3), reordered);
  assert.deepEqual(decodeDisplayPreferences(JSON.stringify({ layoutVersion: 2, homePanels: [...reordered, pin, { kind: 'metric', id: 'unknown' }] })).homePanels, reordered);
});

test('builds independent pin panels for each reporting plugin, device, and connector', () => {
  const reading = (pluginId, deviceId, connectorId, component = 'GpuPin', metric = 'Current') => ({
    identity: { pluginId, deviceId, connectorId, component, metric }, value: 1, quality: 'Valid',
  });
  const asus = reading('asus-astral', 'gpu1', null);
  const wireView = reading('wireview-pro2', 'wv1', null);
  const msi1 = reading('msi-psu', 'psu1', '1', 'PsuPin');
  const msi2 = reading('msi-psu', 'psu1', '2', 'PsuPin');
  const otherPsu = reading('msi-psu', 'psu2', '1', 'PsuPin');
  const board = reading('wireview-pro2', 'wv1', null, 'MonitorBoard', 'Temperature');
  const sources = pinPanelSources(groupMetrics([asus, wireView, msi1, msi2, otherPsu, board], 'power'));
  assert.equal(sources.size, 5);
  for (const pin of [asus, wireView, msi1, msi2, otherPsu]) {
    const { pluginId, deviceId, connectorId } = pin.identity;
    const key = homePanelKey({ kind: 'pins', pluginId, deviceId, connectorId });
    assert.deepEqual(sources.get(key)?.pins, [pin]);
  }
});

test('hides only MSI connectors with a valid zero total current', () => {
  const reading = (connectorId, value, quality = 'Valid', component = 'PsuConnector') => ({
    identity: { connectorId, component, metric: 'Current' }, value, quality,
  });
  const zero = reading('1', 0);
  const draw = reading('2', 0.01);
  const device = reading(null, 25, 'Valid', 'Psu');
  const group = { source: 'msi-psu', readings: [zero, reading('1', 0, 'Valid', 'PsuPin'), draw, device] };
  const ids = (group, hide) => powerConnectorGroups(group, hide).map(([id]) => id);

  assert.deepEqual(ids(group, true), ['2', null]);
  assert.deepEqual(ids(group, false), ['1', '2', null]);
  assert.deepEqual(ids({ ...group, source: 'wireview-pro2' }, true), ['1', '2', null]);
  assert.deepEqual(ids({ ...group, readings: [reading('1', 0, 'Stale'), reading('2', null), device] }, true), ['1', '2', null]);
  assert.deepEqual(ids({ ...group, readings: [reading('1', 0.01), draw, device] }, true), ['1', '2', null]);
});

test('filters temperature separately from connector faults and rejects invalid stored flags', () => {
  const preferences = decodeNotificationPreferences('{"categories":2,"showTitle":false}');
  assert.equal(preferences.showTitle, false);
  assert.equal(allowsWarning(preferences, warningCategory('wireview-pro2', 'temperature')), true);
  assert.equal(allowsWarning(preferences, warningCategory('wireview-pro2', 'current')), false);
  assert.equal(allowsWarning(preferences, warningCategories.safeguard), false);
  assert.throws(() => decodeNotificationPreferences('{"categories":16,"showTitle":false}'));
});

test('recognizes new Safeguard+ events without replaying history or simulations', () => {
  const events = new WarningEvents();
  const timestamp = new Date(now).toISOString();
  const historical = { id: '08b8cd72-e449-43dd-a959-8418dc239f51', connector: 1, startedAt: new Date(now - 10_000).toISOString() };
  const triggered = { id: '08b8cd72-e449-43dd-a959-8418dc239f52', connector: 2, startedAt: timestamp };
  const simulated = { ...triggered, id: '08b8cd72-e449-43dd-a959-8418dc239f53', isSimulation: true };
  const frame = (sequence, safeguardExecutions) => decodeFrame(JSON.stringify({
    schemaVersion: 1, sequence, timestamp, sensors: [], safeguardExecutions,
  }));
  assert.deepEqual(events.receive(frame(1, [historical])), []);
  const notices = events.receive(frame(2, [historical, triggered, simulated]));
  assert.equal(notices.length, 1);
  assert.equal(notices[0].category, warningCategories.safeguard);
  assert.deepEqual(notices[0].incident, { id: triggered.id, kind: 'safeguard' });
  assert.deepEqual(events.receive(frame(3, [historical, triggered, simulated])), []);
});

test('formats all Celsius readings using the selected temperature unit', () => {
  const reading = { identity: { component: 'MonitorBoard', metric: 'Temperature' }, quality: 'Valid', unit: 'Celsius', value: 30 };
  assert.equal(formatReading(reading), '30 °C');
  assert.equal(formatReading(reading, 'fahrenheit'), '86 °F');
  assert.equal(formatReading({ ...reading, value: 0 }, 'fahrenheit'), '32 °F');
  assert.equal(formatReading({ ...reading, value: null }, 'fahrenheit'), 'Unavailable');
});

test('prioritizes paired routes and bounds reconnect delays', () => {
  const computer = decodePairingCode(JSON.stringify(invite), now);
  assert.deepEqual(destinations(computer), [
    { route: 'local', address: computer.localAddress }, { route: 'remote', address: computer.remoteAddress },
  ]);
  assert.deepEqual(destinations({ ...computer, remoteAddress: computer.localAddress }), [
    { route: 'local', address: computer.localAddress },
  ]);
  assert.equal(retryDelay(100), 30_000);
  assert.equal(retryDelay(1), 1_000);
  assert.equal(sessionResult({ status: 401 }), 'revoked');
  assert.equal(sessionResult({ status: 0, keyMismatch: true }), 'changed-key');
  assert.equal(sessionResult({ status: 204 }), 'connect');
});

test('allows a full local session check after the first remote fallback has failed', () => {
  const routes = destinations(decodePairingCode(JSON.stringify(invite), now));
  const [local, remote] = routes;

  assert.equal(localProbeTimeout(local, routes.length, 0), 3_000);
  assert.equal(localProbeTimeout(remote, routes.length, 0), undefined);
  assert.equal(localProbeTimeout(local, routes.length, 1), undefined);
  assert.equal(localProbeTimeout(local, 1, 0), undefined);
});

test('keeps compatibility and access failures distinct from a PC that did not respond', () => {
  assert.equal(sessionResult({ status: 404 }), 'connect');
  assert.equal(sessionResult({ status: 0, localNetworkDenied: true }), 'local-network-denied');
  assert.equal(selectConnectionIssue({ local: 'local-network-denied', remote: 'unreachable' }), 'local-network-denied');
  assert.equal(selectConnectionIssue({ local: 'changed-key', remote: 'incompatible' }), 'incompatible');
  assert.equal(selectConnectionIssue({ local: 'unreachable', remote: 'no-readings' }), 'no-readings');
  assert.equal(selectConnectionIssue({ local: 'unreachable' }), 'unreachable');
});

test('only offers a switch from a distinct remote connection', () => {
  const computer = decodePairingCode(JSON.stringify(invite), now);
  const [local, remote] = destinations(computer);
  assert.equal(localSwitchAddress(computer, remote), computer.localAddress);
  assert.equal(localSwitchAddress(computer, local), null);
  assert.equal(localSwitchAddress(computer, null), null);
  assert.equal(localSwitchAddress(computer, { ...remote, address: computer.localAddress }), null);
});

test('matches WireView fault flags and keeps zero boost durations distinguishable', () => {
  const reading = (component, metric, value, channel = null) => ({
    identity: { component, metric, channel }, value, unit: 'Count', quality: value === null ? 'Unavailable' : 'Valid',
  });
  assert.deepEqual(wireViewFaults([
    reading('MonitorBoard', 'FaultStatus', 0x0a), reading('MonitorBoard', 'FaultLog', 0x28),
  ]), [
    { name: 'Overtemperature', status: 'Active' },
    { name: 'Wire overcurrent', status: 'Active / Logged' },
    { name: 'Current imbalance', status: 'Logged' },
  ]);
  assert.deepEqual(boostLimitRows([
    reading('GpuPerformance', 'ActiveClockReasons', 4), reading('GpuPerformance', 'SupportedClockReasons', 5),
    reading('GpuPerformance', 'ClockLimitDuration', 0, 4),
  ]), [{ name: 'GPU idle', active: false, seconds: null }, { name: 'Software power cap', active: true, seconds: 0 }]);
});

test('validates incident pagination and rejects mismatched reports', () => {
  const incident = {
    id: '12345678-1234-1234-1234-123456789abc', kind: 'safeguard', title: 'Test report',
    source: 'Safeguard+', status: 'Simulated', startedAt: new Date(now).toISOString(), connector: 2,
  };
  const page = decodeIncidentPage(JSON.stringify({ items: [incident], next: null }));
  assert.equal(page.items[0].connector, 2);
  const report = decodeIncident(JSON.stringify({ ...incident, delayMs: 0, steps: [{ name: 'Test', result: 'OK', exitCode: 0 }] }), page.items[0]);
  assert.equal(report.delayMs, 0);
  assert.equal(report.steps[0].exitCode, 0);
  assert.throws(() => decodeIncident(JSON.stringify({ ...incident, kind: 'warning' }), page.items[0]), /invalid incident/);
  assert.throws(() => decodeIncidentPage('{"items":[],"next":"../configuration"}'), /invalid history/);
});

test('restores desktop schemes in both modes and validates custom colors', () => {
  for (const [scheme, dark, light] of schemes) {
    for (const mode of [true, false]) {
      const appearance = { ...defaultAppearance, scheme, light: mode };
      assert.deepEqual(decodeAppearance(JSON.stringify(appearance)), appearance);
      assert.equal(selectedPalette(appearance).primary, (mode ? light : dark).split(' ')[0]);
    }
  }
  const custom = { primary: '#FFFFFF', secondary: '#FFFFFF', tertiary: '#FFFFFF', background: '#FFFFFF' };
  const value = { ...defaultAppearance, scheme: 'Custom', custom };
  assert.notEqual(themeColors(value).accent, custom.background);
  assert.deepEqual(decodeAppearance(JSON.stringify({ ...value, custom: { ...custom, primary: 'invalid' } })), defaultAppearance);
});

test('targets the original slots for drops between tiles and around full-width panels', () => {
  const slots = [
    { x: 0, y: 0, width: 300, height: 150 },
    { x: 0, y: 160, width: 145, height: 80 },
    { x: 155, y: 160, width: 145, height: 80 },
    { x: 0, y: 250, width: 300, height: 200 },
  ];
  assert.equal(homeDropIndex(slots, 200, 205, 0), 2);
  assert.equal(homeDropIndex(slots, 150, 205, 2), 2);
  assert.equal(homeDropIndex(slots, 50, 248, 1), 3);
  assert.equal(homeDropIndex(slots, -20, -20, 2), 0);
});

test('round-trips custom colors through the picker including grayscale and red at both ends of the hue strip', () => {
  for (const hex of ['#39EED1', '#236872', '#7C57CE', '#000000', '#777777', '#FFFFFF', '#FF0100', '#FF0001']) {
    assert.equal(hsvToHex(hexToHsv(hex)), hex);
  }
  assert.equal(hsvToHex({ hue: 0, saturation: 1, brightness: 1 }), '#FF0000');
  assert.equal(hsvToHex({ hue: 360, saturation: 1, brightness: 1 }), '#FF0000');
});

test('uses the service pin limit for the exact plugin, device, and connector', () => {
  const msi = { pluginId: 'msi-psu', deviceId: 'psu1' };
  const wireView = { pluginId: 'wireview-pro2', deviceId: 'wire1' };
  const frame = decodeFrame(JSON.stringify({
    schemaVersion: 1, sequence: 1, timestamp: new Date().toISOString(), sensors: [],
    pinWarningLimits: [
      { ...msi, connectorId: '2', overcurrentAmperes: 8 },
      { ...msi, connectorId: '1', overcurrentAmperes: 6 },
      { ...wireView, overcurrentAmperes: 9.2 },
    ],
  }));

  assert.equal(pinWarningLimit(frame.pinLimits, { ...msi, connectorId: '1' }), 6);
  assert.equal(pinWarningLimit(frame.pinLimits, { ...msi, connectorId: '2' }), 8);
  assert.equal(pinWarningLimit(frame.pinLimits, { ...msi, connectorId: '3' }), undefined);
  assert.equal(pinWarningLimit(frame.pinLimits, { ...msi, deviceId: 'psu2', connectorId: '1' }), undefined);
  assert.equal(pinWarningLimit(frame.pinLimits, { ...wireView, connectorId: null }), 9.2);
});

test('uses valid pin currents for the spread and reports their channels', () => {
  const pin = (channel, value, quality = 'Valid', metric = 'Current') => ({ identity: { channel, metric }, value, quality });
  assert.deepEqual(pinCurrentSummary([pin(1, 0.25), pin(2, 2, 'Missing'), pin(3, 0.5), pin(4, 12, 'Valid', 'Voltage')]), {
    delta: 0.25, high: { channel: 3, value: 0.5 }, low: { channel: 1, value: 0.25 },
  });
  assert.equal(pinCurrentSummary([pin(1, 1), pin(2, null)]), null);
});

test('restores existing palettes and persists the panel glow preference', () => {
  const { panelGlow, ...previous } = { ...defaultAppearance, scheme: 'Ultraviolet' };
  assert.deepEqual(decodeAppearance(JSON.stringify(previous)), { ...previous, panelGlow: false });
  const enabled = decodeAppearance(JSON.stringify({ ...previous, panelGlow: true }));
  assert.equal(themeColors(enabled).panelGlow, true);
  assert.equal(themeColors(enabled).accent, themeColors({ ...enabled, panelGlow: false }).accent);
});

test('offline demo feeds all three power tabs and a populated GPU page', () => {
  const frame = demoFrame(now, []);
  const groups = hardwareTabGroups(frame.sensors, 'power');
  assert.deepEqual(groups.map(group => group.source), ['wireview-pro2', 'asus-astral', 'msi-psu']);
  assert.equal(frame.reportingSources, 3);
  const [gpu] = gpuDeviceGroups(frame.sensors);
  assert.ok(gpuStatusRows(gpu.readings).some(row => row.reading.identity.component === 'GpuCrossbar'));
  assert.ok(gpuConnectorPower(frame.sensors, frame.connectorPowerKey, gpu.readings[0].identity.deviceId, true).value > 0);
  assert.equal(new Set(frame.sensors.map(r => r.identity.key)).size, frame.sensors.length);
  const msi = groups[2];
  assert.deepEqual(powerConnectorGroups(msi, false).map(([id]) => id), ['1', '2']);
  assert.deepEqual(powerConnectorGroups(msi, true).map(([id]) => id), ['1']);
  assert.ok(msi.readings.every(r => r.identity.metric === 'Current'));
  assert.notDeepEqual(frame.sensors, demoFrame(now + 2000, []).sensors);
});

test('demo alerts change readings, capture incident details and clear without delivering system notifications', () => {
  let incidents = [];
  for (const alert of demoAlerts) {
    incidents = triggerDemoAlert(incidents, alert, now);
    assert.equal(triggerDemoAlert(incidents, alert, now + 1), incidents);
  }
  const active = demoFrame(now, incidents);
  assert.equal(active.warnings.length, 3);
  assert.deepEqual(new WarningEvents().receive(active), []);
  for (const incident of incidents) {
    assert.ok(incident.readings.length);
    assert.ok(incident.readings.every(r => r.identity.pluginId === incident.source));
    assert.ok(active.warnings.some(w => w.episodeId === incident.id));
  }
  const sample = (source, component, metric, channel) =>
    incidents.find(item => item.source === source).readings.find(r => r.identity.component === component
      && r.identity.metric === metric && r.identity.channel === channel).value;
  assert.equal(sample('asus-astral', 'GpuCore', 'Temperature', null), 88);
  assert.equal(sample('wireview-pro2', 'MonitorBoard', 'Temperature', 1), 82);
  assert.equal(sample('msi-psu', 'PsuPin', 'Current', 3), 10.2);
  const cleared = clearDemoAlerts(incidents, now + 2000);
  assert.equal(demoFrame(now + 2000, cleared).warnings.length, 0);
  assert.ok(cleared.every(item => item.endedAt && item.status === 'Cleared'));
  assert.equal(cleared[0].readings, incidents[0].readings);
  assert.equal(triggerDemoAlert(cleared, demoAlerts[0], now + 3000).length, 4);
});
