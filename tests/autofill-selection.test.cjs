const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', 'MainForm.Autofill.cs'), 'utf8');
const start = source.indexOf('private const string FillFocusedCredentialJs = @"');
assert.notEqual(start, -1);
const bodyStart = source.indexOf('@"', start) + 2;
const script = source.slice(bodyStart, source.indexOf('";', bodyStart)).replace(/""/g, '"');

class Input {
  constructor(type, options = {}) {
    Object.assign(this, { tagName: 'INPUT', type, isConnected: true, events: [], _value: '' }, options);
  }
  get value() { return this._value; }
  set value(value) { this._value = value; }
  getClientRects() { return this.hidden ? [] : [{}]; }
  dispatchEvent(event) { this.events.push(event.type); }
}

function run(input, kind = 'username', origin = 'https://forum.hr') {
  const fill = vm.runInNewContext(script, {
    HTMLInputElement: Input,
    location: { origin: 'https://forum.hr' },
    getComputedStyle: () => ({ visibility: 'visible', display: 'block' }),
    Event: class { constructor(type) { this.type = type; } },
  });
  return fill(input, kind, kind === 'username' ? 'alice' : 'secret', 'secret', origin);
}

function form(...inputs) {
  const result = { elements: inputs };
  for (const input of inputs) input.form = result;
}

test('choosing a username also fills the paired password', () => {
  const user = new Input('text'), password = new Input('password');
  form(user, password);
  assert.equal(run(user), true);
  assert.equal(user.value, 'alice');
  assert.equal(password.value, 'secret');
  assert.deepEqual(password.events, ['input', 'change']);
});

test('never fill unrelated, hidden, new-password or ambiguous fields', () => {
  const user = new Input('text'), other = new Input('password');
  form(other);
  form(user);
  run(user);
  assert.equal(other.value, '');
  const hidden = new Input('password', { hidden: true });
  const fresh = new Input('password', { autocomplete: 'new-password' });
  form(user, hidden, fresh);
  run(user);
  assert.equal(hidden.value, '');
  assert.equal(fresh.value, '');
  const first = new Input('password'), second = new Input('password');
  form(user, first, second);
  run(user);
  assert.equal(first.value, '');
  assert.equal(second.value, '');
});

test('password-only selection and origin checks still work', () => {
  const password = new Input('password');
  assert.equal(run(password, 'password', 'https://other.example'), false);
  assert.equal(password.value, '');
  assert.equal(run(password, 'password'), true);
  assert.equal(password.value, 'secret');
});

test('switching accounts replaces the paired password', () => {
  const user = new Input('email'), password = new Input('password');
  password.value = 'old';
  form(user, password);
  assert.equal(run(user), true);
  assert.equal(user.value, 'alice');
  assert.equal(password.value, 'secret');
});

test('finds a unique password in a separate open shadow root', () => {
  const user = new Input('text'), password = new Input('password');
  const shadow = { querySelectorAll(sel) { return sel === '*' ? [] : [password]; } };
  user.ownerDocument = {
    querySelectorAll(sel) { return sel === '*' ? [{ shadowRoot: shadow }] : []; },
  };
  assert.equal(run(user), true);
  assert.equal(user.value, 'alice');
  assert.equal(password.value, 'secret');
});

test('does not guess between multiple visible passwords', () => {
  const user = new Input('text'), first = new Input('password'), second = new Input('password');
  user.ownerDocument = {
    querySelectorAll(sel) { return sel === '*' ? [] : [first, second]; },
  };
  assert.equal(run(user), true);
  assert.equal(first.value, '');
  assert.equal(second.value, '');
});
