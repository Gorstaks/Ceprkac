const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', 'MainForm.Autofill.cs'), 'utf8');
const start = source.indexOf('private const string AutofillAssistJs = @"');
assert.notEqual(start, -1);
const bodyStart = source.indexOf('@"', start) + 2;
const bodyEnd = source.indexOf('";', bodyStart);
const script = source.slice(bodyStart, bodyEnd).replace(/""/g, '"');

function input(options = {}) {
  return {
    tagName: 'INPUT', type: 'text', name: '', id: '', autocomplete: '', placeholder: '',
    disabled: false, readOnly: false, value: '', labels: [], form: null,
    getClientRects() { return this.hidden ? [] : [{}]; },
    getAttribute(name) { return this.attributes?.[name] || ''; },
    ...options,
  };
}

function form(...elements) {
  const f = { tagName: 'FORM', elements, id: 'login', getAttribute() { return '/login'; } };
  for (const el of elements) el.form = f;
  return f;
}

function harness(pathname = '/') {
  const handlers = {}, messages = [];
  vm.runInNewContext(script, {
    window: {},
    document: { addEventListener(type, fn) { handlers[type] = fn; } },
    chrome: { webview: { postMessage(data) { messages.push(JSON.parse(data)); } } },
    getComputedStyle() { return { visibility: 'visible', display: 'block' }; },
    location: { pathname, href: 'https://www.forum.hr' + pathname },
  });
  return {
    messages,
    click(el) { handlers.click({ isTrusted: true, target: el }); },
    shadowClick(el) { handlers.click({ isTrusted: true, target: {}, composedPath: () => [el, {}] }); },
    submit(f) { handlers.submit({ target: f }); },
  };
}

test('Croatian and other languages work with an unannotated login form', () => {
  for (const label of ['Korisničko ime', '用户名', 'Имя пользователя', 'اسم المستخدم', 'Benutzername']) {
    const user = input({ labels: [{ textContent: label }], value: 'alice' });
    const password = input({ type: 'password', value: 'secret' });
    const f = form(user, password), h = harness();
    h.click(user);
    h.click(password);
    h.submit(f);
    assert.deepEqual(h.messages.map(m => m.type), ['credential-focus', 'credential-focus', 'password-submit']);
    assert.equal(h.messages[0].field, 'username');
    assert.equal(h.messages[1].field, 'password');
    assert.equal(h.messages[2].username, 'alice');
  }
});

test('underscore-separated vBulletin fields and username-first autocomplete work', () => {
  const user = input({ name: 'vb_login_username' });
  form(user, input({ type: 'password' }));
  const h = harness();
  h.click(user);
  h.click(input({ autocomplete: 'section-login username' }));
  assert.deepEqual(h.messages.map(m => m.field), ['username', 'username']);
});

test('username-first login forms work with unrecognized labels', () => {
  const user = input({ labels: [{ textContent: 'اسم المستخدم' }] });
  form(user);
  const h = harness();
  h.click(user);
  assert.equal(h.messages[0].field, 'username');
});

test('a lone text field outside a login form does not trigger suggestions', () => {
  const field = input({ labels: [{ textContent: 'Search' }] });
  const f = form(field);
  f.id = 'newsletter';
  f.getAttribute = () => '/subscribe';
  const h = harness('/news');
  h.click(field);
  assert.equal(h.messages.length, 0);
});

test('email or username in a login dialog on an unrelated page offers accounts', () => {
  const field = input({ attributes: { 'aria-label': 'Email or username' } });
  const h = harness('/r/croatia/comments/example');
  h.click(field);
  assert.equal(h.messages[0].field, 'username');
});

test('retargeted clicks use the input inside an open shadow root', () => {
  const field = input({ placeholder: 'Email or username' });
  const h = harness('/r/croatia/comments/example');
  h.shadowClick(field);
  assert.equal(h.messages[0].field, 'username');
});

test('email alone on an unrelated page does not offer passwords', () => {
  const field = input({ type: 'email', placeholder: 'Email' });
  const h = harness('/news');
  h.click(field);
  assert.equal(h.messages.length, 0);
});

test('unrelated, hidden, ambiguous and new-password fields do not trigger suggestions', () => {
  const search = input({ name: 'search' }), user = input(), other = input();
  const password = input({ type: 'password' });
  form(search, user, other, password);
  const h = harness();
  for (const el of [search, user, other, input({ hidden: true, autocomplete: 'username' }),
    input({ type: 'password', autocomplete: 'new-password' })]) h.click(el);
  assert.equal(h.messages.length, 0);
});
