/*
 * The branch console.
 *
 * PLAIN JAVASCRIPT, NO BUILD STEP, NO FRAMEWORK, NO CDN. The node's whole
 * purpose is to keep a hospital working when the internet is gone, so a console
 * that fetched a framework from a CDN would be broken in exactly the situation
 * it exists for. Everything here is served by the node itself.
 *
 * NOTHING FROM THE SERVER IS EVER WRITTEN AS HTML. Every value goes in through
 * textContent. Patient names and complaints arrive from the cloud and from other
 * branches, so they are somebody else's input twice over; `innerHTML` with any
 * of it would be a stored cross-site-scripting hole reachable by whoever can
 * register a patient anywhere in the hospital.
 *
 * THE TOKEN LIVES IN sessionStorage, not localStorage. Closing the tab ends it,
 * which is the right default for a shared workstation at a reception desk, and
 * it still survives the reloads that matter.
 */
(function () {
  'use strict';

  var API = '/api/hms';

  /*
   * A SECOND BASE, AND THE SPLIT IS THE SCHEMA'S.
   *
   * Everything under /api/hms is the hospital's data and synchronises with the
   * cloud. A printer belongs to THIS computer and never leaves it — see
   * node-local.sql, where the `node_` prefix is the whole guarantee that such a
   * table cannot reach a push. Serving its endpoints from the same shelf as the
   * patients would invite the first person adding a sync table to assume it was
   * one.
   */
  var NODE_API = '/api/node';
  var TOKEN_KEY = 'hms.token';

  /*
   * THE COLOUR SCHEME, and why it is localStorage rather than sessionStorage.
   *
   * The token is per-tab on purpose (closing the tab ends the shift); the
   * scheme is a property of THE MACHINE IN THE ROOM — a reception desk under a
   * window at midday, a ward station at 3 a.m. — so it must survive the tab
   * closing and the next person signing in. It holds no patient data and no
   * credential, so persisting it costs nothing.
   */
  var THEME_KEY = 'hms.theme';
  var THEMES = ['auto', 'light', 'dark'];

  /*
   * ── THE HOSPITAL'S COLOUR, WHICH IS NOT THIS MACHINE'S ────────────────
   *
   * Item 13 of the 20 December change requests. Two settings that look alike
   * and are not:
   *
   *   THEME_KEY  light / dark / auto. A property of THE MACHINE IN THE ROOM,
   *              chosen by whoever is at it, kept in localStorage.
   *   SCHEME_KEY slate / maroon / blue / green. A property of THE HOSPITAL,
   *              chosen once in the cloud's Settings screen and arriving with
   *              every sign-in as `settings.appearance.theme`.
   *
   * They compose on separate attributes — see the data-scheme note in
   * console.css — so a night nurse may darken a maroon console without
   * turning it grey.
   *
   * CACHED FOR THE SAME REASON THE HOSPITAL'S NAME IS: the sign-in card is
   * drawn before anybody has logged in, and a console that repaints itself a
   * second after the password is accepted looks like a fault. A colour is not
   * a credential and not patient data.
   *
   * THE SET IS CLOSED HERE TOO. The cloud clamps it and re-checks the word
   * before it reaches the attribute; this does the same rather than trusting
   * it, because an unknown name would leave the sidebar painted with tokens
   * nothing defines — a menu of invisible writing, not a wrong colour.
   */
  var SCHEME_KEY = 'hms.scheme';
  var SCHEMES = ['slate', 'maroon', 'blue', 'green'];
  var THEME_LABEL = { auto: 'Auto', light: 'Light', dark: 'Dark' };
  var THEME_SAID = {
    auto: 'Colour scheme: following this machine. Change it.',
    light: 'Colour scheme: light. Change it.',
    dark: 'Colour scheme: dark. Change it.'
  };
  var DEVICE_KEY = 'hms.device';

  /*
   * The clinical flow, which is also the order the tiles read in.
   *
   * THESE ARE THE CLOUD'S STATUS STRINGS (VisitStatus.php / VisitStatus.cs) and
   * not a set this file chose. hms_visits.status syncs, so a value only this
   * console knows is a visit nobody upstream can read. An unknown one arriving
   * from the server is appended rather than dropped, so a status added on the
   * cloud shows up here as an extra tile instead of vanishing.
   *
   * `cancelled` is deliberately LAST and not beside `closed`: both are final,
   * but one is a day's work finished and the other is a day's work abandoned,
   * and a dashboard that reads them as the same tile hides the difference.
   */
  var QUEUE_ORDER = [
    'registered', 'waiting_triage', 'waiting_doctor', 'in_consultation',
    'waiting_lab', 'lab_done', 'waiting_payment', 'waiting_pharmacy',
    'closed', 'cancelled'
  ];

  /* The two that are not benches: VisitStatus.IsFinal is exactly these. */
  var OUTCOME = ['closed', 'cancelled'];

  /*
   * THE MODULES THIS CONSOLE ACTUALLY HAS A SCREEN FOR.
   *
   * The cloud's matrix covers 28 modules across 13 roles; this node draws four
   * tabs. Printing the whole row told a midwife she may reach "maternity" and
   * "theatre" on a console that has neither, so "You may reach" is filtered
   * through this list. KEEP IT IN STEP with what the tabs and row actions
   * gate on — every value here appears in a may() call somewhere below.
   */
  var NODE_MODULES = ['patients', 'visits', 'vitals', 'sync', 'admin'];

  var NODE_MODULE_LABEL = {
    patients: 'patients',
    visits: 'queues and visits',
    vitals: 'triage observations',
    sync: 'syncing',
    admin: 'this machine\u2019s settings'
  };

  /* Shorter than the server's own labels, because these sit in a tile. The
     server's `statusLabel` is used wherever there is room for a sentence. */
  var LABELS = {
    registered: 'Registered',
    waiting_triage: 'Triage',
    waiting_doctor: 'Doctor',
    in_consultation: 'With doctor',
    waiting_lab: 'Lab',
    lab_done: 'Lab done',
    waiting_payment: 'Payment',
    waiting_pharmacy: 'Pharmacy',
    closed: 'Closed',
    cancelled: 'Cancelled'
  };

  /*
   * The same statuses again, as something you can put in a SENTENCE.
   *
   * A tile label is a noun and a confirmation is a clause, and one cannot be
   * made from the other: "sent to " + "With doctor".toLowerCase() produced
   * "sent to with doctor". Written out, each reads as a person would say it.
   */
  var MOVED = {
    registered: 'back at reception',
    waiting_triage: 'in the triage queue',
    waiting_doctor: 'waiting for the doctor',
    in_consultation: 'in with the doctor',
    waiting_lab: 'waiting for the lab',
    lab_done: 'back from the lab',
    waiting_payment: 'waiting to pay',
    waiting_pharmacy: 'waiting at the pharmacy',
    closed: 'visit closed',
    cancelled: 'visit cancelled'
  };

  /* SRS 4.2: these roles may send a patient to any queue at any time. The node
     enforces it (VisitStatus.MayMove); this is only whether to OFFER it. */
  var MAY_SEND_ANYWHERE = ['cashier', 'admin', 'owner'];

  var state = {
    token: '',
    user: null,
    view: 'queues',
    queue: null,
    counts: {},
    poll: 0,
    patient: null,

    /* module -> 'view' | 'create' | 'all', as the SERVER computed it. Never
       built here; see may(). */
    permissions: {},

    /* How many rows of the open queue are showing. Grows by PAGE on "Show
       more" and resets whenever the queue changes. */
    shown: 0,

    /* The same, for a search. Separate from `shown` because moving between the
       two views must not carry one list's page depth onto the other. */
    found: 0,

    editing: null,
    idle: { at: 0, warned: false, timer: 0 }
  };

  /* One page of a queue or a search. Twenty-five is about a screen on the
     tablet this runs on; the server's own default is higher and irrelevant
     here, because what matters is how much somebody can take in at once. */
  var PAGE = 25;

  /*
   * THE SERVER'S OWN SEARCH CEILING, MIRRORED. PatientRepository.SearchAsync
   * clamps the limit to 200, so asking for 201 returns 200 and "there is more"
   * reads as false at exactly the point it stops being true. The console
   * therefore stops offering "show more" at the ceiling and says what it is —
   * rather than silently presenting a truncated list as a complete one, which
   * is the whole failure this pagination exists to remove.
   *
   * If the repository's clamp changes, change this with it.
   */
  var FIND_CEILING = 200;

  /* The console's own thresholds for how loudly a wait reads. Coarse on
     purpose — the question is "which three of these twenty have been here too
     long", not "how many minutes exactly". */
  var WAIT_LONG = 30;
  var WAIT_VERY_LONG = 60;

  /* How long before the idle warning, as a fraction of the server's own
     timeout. Warning at the moment the session dies would be useless. */
  var IDLE_WARN_AT = 0.75;

  /* ── DOM helpers ──────────────────────────────────────────────────────── */

  function $(id) { return document.getElementById(id); }

  /* Build an element. `text` goes in as text, never as markup. */
  function el(tag, className, text) {
    var node = document.createElement(tag);
    if (className) { node.className = className; }
    if (text !== undefined && text !== null) { node.textContent = String(text); }
    return node;
  }

  function clear(node) {
    while (node.firstChild) { node.removeChild(node.firstChild); }
    return node;
  }

  function show(node, visible) { node.hidden = !visible; }

  function label(status) {
    if (LABELS[status]) { return LABELS[status]; }
    if (!status) { return '—'; }

    /* An unknown status — one the cloud gained and this console has not been
       told about — is tidied the way the server tidies it: underscores out,
       first letter up. Leaving them in reads as a leaked database value. */
    return status.charAt(0).toUpperCase() + status.slice(1).replace(/_/g, ' ');
  }

  /* SRS 4.2, offered only to the roles that have it. The node decides; this
     only decides whether to draw the control. */
  function maySendAnywhere() {
    /*
     * THE ROLE IS NOT ENOUGH, AND owner IS THE PROOF.
     *
     * SRS 4.2 names the roles that may send a patient out of the usual order,
     * and this checked that list alone — but the node gates the MOVE itself on
     * permit.Require('visits', AccessLevel.Create), and the matrix grants owner
     * only visits:VIEW. An owner was therefore offered "Elsewhere…" and every
     * queue behind it, all of which answer 403. Same defect as the "Send to"
     * group had: a role list standing in for the permission the server
     * actually checks. Both gates, because both are real.
     */
    if (!may('visits', 'create')) { return false; }

    var roles = (state.user && state.user.roles) || [];

    for (var i = 0; i < roles.length; i++) {
      if (MAY_SEND_ANYWHERE.indexOf(roles[i]) >= 0) { return true; }
    }

    return false;
  }

  /*
   * May this person do this?
   *
   * THE ANSWER CAME FROM THE SERVER. state.permissions is PermissionMatrix's
   * own output for the signed-in roles, sent at login — not a copy of SRS 3.2
   * transcribed into JavaScript, which would be a third copy of the table that
   * no test compares against the cloud's.
   *
   * IT DECIDES WHETHER TO DRAW A CONTROL AND NOTHING ELSE. Every action is
   * refused again by the service, against the same matrix. Hiding a button is
   * courtesy; the lock is on the other side.
   */
  var RANK = { view: 1, create: 2, all: 3 };

  function may(module, level) {
    var held = state.permissions && state.permissions[module];

    if (!held) { return false; }

    return (RANK[held] || 0) >= (RANK[level] || 0);
  }

  /* ── Time ─────────────────────────────────────────────────────────────── */

  /*
   * The node stores timestamps as 'yyyy-MM-dd HH:mm:ss' IN UTC
   * (SqliteDatabasePort writes `at.UtcDateTime`). Two things follow, and getting
   * either wrong misreports how long somebody has been waiting:
   *
   *   - the 'Z' must be added, or the browser reads it as local time and every
   *     wait is out by the machine's offset — three hours here;
   *   - the space must become a 'T', because a space-separated datetime is not
   *     in the format the ECMAScript spec requires engines to parse, and Safari
   *     has historically returned NaN for it.
   */
  function parseUtc(text) {
    if (!text) { return null; }
    var at = new Date(String(text).trim().replace(' ', 'T') + 'Z');
    return isNaN(at.getTime()) ? null : at;
  }

  function ago(text) {
    var at = parseUtc(text);
    if (!at) { return ''; }

    var seconds = Math.floor((Date.now() - at.getTime()) / 1000);
    if (seconds < 0) { seconds = 0; }
    if (seconds < 60) { return 'just now'; }

    var minutes = Math.floor(seconds / 60);
    if (minutes < 60) { return minutes + 'm'; }

    var hours = Math.floor(minutes / 60);
    if (hours < 24) {
      var rest = minutes % 60;
      return rest ? hours + 'h ' + rest + 'm' : hours + 'h';
    }

    var days = Math.floor(hours / 24);
    return days + (days === 1 ? ' day' : ' days');
  }

  /*
   * The same elapsed time as a PHRASE. `ago` returns a bare token for a queue
   * row ('4m', 'just now'); a sentence needs 'X ago' — but not for 'just now',
   * which already reads as one. Appending it blindly produced "just now ago".
   */
  /*
   * A wait the server has already counted, in words.
   *
   * ITS OWN FUNCTION AND NOT ago(), because the two answer different
   * questions: ago() turns a timestamp into "3 hours ago", and this turns a
   * number of minutes into "waiting 3 h". The word "ago" on a queue reads as
   * when something happened; what the person calling the next patient needs is
   * how long they have been standing there.
   */
  function waiting(minutes) {
    if (minutes < 1) { return 'just now'; }
    if (minutes < 60) { return minutes + ' min'; }

    var hours = Math.floor(minutes / 60);
    var rest = minutes % 60;

    if (hours < 8) { return hours + ' h' + (rest ? ' ' + rest + ' min' : ''); }
    if (hours < 48) { return hours + ' h'; }

    /*
     * PAST TWO DAYS, SAY DAYS. This returned raw hours without a ceiling, so a
     * visit left open over a week read "170 h" — while the vitals line 30px
     * away on the same row said "taken 7 days ago". One duration, two
     * renderings, neither of which anybody converts in their head.
     */
    var days = Math.floor(hours / 24);

    return days + (days === 1 ? ' day' : ' days');
  }

  /*
   * HOW OLD, IN ONE VOCABULARY.
   *
   * The Find list rendered "34 years" for a patient registered by age and
   * "born 1994-02-08" for one registered by date of birth — in the SAME list,
   * so the column could not be compared at a glance. A date of birth is a
   * record; an age is what a clinician reads. Derive the one from the other
   * and keep the date for the card.
   */
  function ageText(patientish) {
    var years = patientish.ageYears;

    if (years === undefined || years === null) { years = patientish.patientAgeYears; }

    if (years !== undefined && years !== null && years !== '') {
      return years + (Number(years) === 1 ? ' year' : ' years');
    }

    var dob = patientish.dob || patientish.patientDob;
    if (!dob) { return ''; }

    var born = parseUtc(dob) || new Date(dob + 'T00:00:00Z');
    if (isNaN(born.getTime())) { return ''; }

    var now = new Date();
    var age = now.getUTCFullYear() - born.getUTCFullYear();
    var monthDiff = now.getUTCMonth() - born.getUTCMonth();

    if (monthDiff < 0 || (monthDiff === 0 && now.getUTCDate() < born.getUTCDate())) { age -= 1; }

    if (age < 0 || age > 130) { return ''; }

    return age + (age === 1 ? ' year' : ' years');
  }

  function since(text) {
    var text2 = ago(text);
    if (!text2) { return 'unknown'; }
    return text2 === 'just now' ? text2 : text2 + ' ago';
  }

  function exact(text) {
    var at = parseUtc(text);
    return at ? at.toLocaleString() : '';
  }

  /* ── The API ──────────────────────────────────────────────────────────── */

  function ApiError(status, code, message, fields, requestId) {
    this.status = status;
    this.code = code || '';
    this.message = message || 'Something went wrong.';
    this.fields = fields || null;
    this.requestId = requestId || '';
  }

  /*
   * Every call goes through here, so the three answers that need a single
   * consistent reaction get one: a dead session, a field-level refusal, and a
   * node that cannot be reached at all.
   */
  function api(method, path, body, background) {
    return request(API, method, path, body, background);
  }

  /** This computer's own endpoints — printers, and nothing that synchronises. */
  function nodeApi(method, path, body) {
    return request(NODE_API, method, path, body);
  }

  /*
   * A CALL THIS CONSOLE MADE ON ITS OWN SAYS SO.
   *
   * The fifteen-minute sign-out is measured on the server from the last sign of
   * a PERSON, and every authenticated request used to count — so a tab polling
   * its queue tiles every twenty seconds held the session open all night, and
   * the timeout only ever fired on a closed browser. `background` sends
   * X-Hms-Activity: poll, which is the same header the cloud reads, and the
   * server then answers the request without moving the window.
   *
   * It must be set by hand rather than inferred, because the same endpoint is a
   * poll on a timer and a real question when somebody presses refresh.
   */
  function request(base, method, path, body, background) {
    var headers = {};
    if (state.token) { headers.Authorization = 'Bearer ' + state.token; }
    if (body !== undefined) { headers['Content-Type'] = 'application/json'; }
    if (background) { headers['X-Hms-Activity'] = 'poll'; }

    var options = { method: method, headers: headers, cache: 'no-store' };
    if (body !== undefined) { options.body = JSON.stringify(body); }

    return fetch(base + path, options).then(function (response) {
      if (response.status === 204) { return null; }

      return response.text().then(function (text) {
        var payload = null;
        if (text) {
          try { payload = JSON.parse(text); } catch (e) { payload = null; }
        }

        if (response.ok) { return payload; }

        var error = (payload && payload.error) || {};

        /*
         * A 401 on a call we made WITH a token means the session is gone, and
         * every screen must react the same way. The login call carries no
         * token, so a wrong password never lands here — which is the point:
         * "that password is wrong" and "your session timed out" are different
         * sentences and must not be collapsed into one.
         */
        if (response.status === 401 && state.token) {
          signedOut('Your session timed out. Please sign in again.');
        }

        throw new ApiError(
          response.status,
          error.code,
          error.message || ('The node answered ' + response.status + '.'),
          error.fields,
          error.requestId);
      });
    }, function () {
      /*
       * fetch rejects only on a transport failure. Against 127.0.0.1 that means
       * the node itself has stopped — NOT that the internet is down, and saying
       * "check your connection" here would send somebody to the wrong problem.
       */
      throw new ApiError(0, 'node.unreachable',
        'This console cannot reach the node on this machine. It may have stopped — '
        + 'ask whoever looks after this computer to start the hospital node service.',
        null, '');
    });
  }

  /* ── Notices, toasts, field errors ────────────────────────────────────── */

  function notice(node, kind, message, requestId) {
    clear(node);
    node.className = 'notice' + (kind ? ' is-' + kind : '');
    node.appendChild(document.createTextNode(message));

    /* The correlation id is what makes a support call answerable: it is in the
       node's log next to the failure. Shown only when there is one. */
    if (requestId) {
      node.appendChild(el('span', 'notice-id', 'Reference ' + requestId));
    }
    show(node, true);
  }

  function toast(kind, message, requestId) {
    var box = el('div', 'toast' + (kind ? ' is-' + kind : ''), message);
    if (requestId) { box.appendChild(el('span', 'toast-id', 'Reference ' + requestId)); }

    /*
     * A FAILURE INTERRUPTS; A CONFIRMATION WAITS ITS TURN.
     *
     * The toast region is aria-live="polite", which is right for "Grace Atim is
     * now with the doctor" and wrong for "that did not save": polite means the
     * screen reader finishes whatever it is reading first, so the one message
     * that should stop somebody walking away arrives last. Raised per-toast
     * rather than on the region, so only the failures assert.
     */
    var live = $('toasts');
    live.setAttribute('aria-live', kind === 'bad' ? 'assertive' : 'polite');

    live.appendChild(box);
    setTimeout(function () {
      if (box.parentNode) { box.parentNode.removeChild(box); }
    }, kind === 'bad' ? 9000 : 4500);
  }

  /* ── The colour scheme ──────────────────────────────────────────────── */

  function currentTheme() {
    var saved;
    try { saved = localStorage.getItem(THEME_KEY) || 'auto'; } catch (e) { saved = 'auto'; }

    return THEMES.indexOf(saved) >= 0 ? saved : 'auto';
  }

  function applyTheme(name) {
    var root = document.documentElement;

    /* 'auto' REMOVES THE ATTRIBUTE rather than setting it to anything: the
       stylesheet's media query is the fallback, and a value it does not know
       would silently pin the console to light. */
    if (name === 'auto') { root.removeAttribute('data-theme'); }
    else { root.setAttribute('data-theme', name); }

    var button = $('theme-toggle');
    if (!button) { return; }

    var label = $('theme-label');
    if (label) { label.textContent = THEME_LABEL[name]; }
    button.setAttribute('aria-label', THEME_SAID[name]);
  }

  /* The hospital's scheme, or '' for the console's own plain white menu. */
  function currentScheme() {
    var saved;
    try { saved = localStorage.getItem(SCHEME_KEY) || ''; } catch (e) { saved = ''; }

    return SCHEMES.indexOf(saved) >= 0 ? saved : '';
  }

  function applyScheme(name) {
    var root = document.documentElement;

    if (SCHEMES.indexOf(name) < 0) { root.removeAttribute('data-scheme'); }
    else { root.setAttribute('data-scheme', name); }
  }

  /*
   * Take the hospital's scheme from a sign-in and paint with it.
   *
   * A cloud that sends no `appearance` block CLEARS the remembered one rather
   * than keeping it. Turning the scheme off in the hospital's settings has to
   * reach every branch node, and "the last colour we were told about" would
   * leave one machine maroon for as long as nobody reinstalled it.
   */
  function rememberScheme(login) {
    if (!login) { return; }

    var name = settingBlock(login, 'appearance').theme || '';

    if (SCHEMES.indexOf(name) < 0) { name = ''; }

    try {
      if (name) { localStorage.setItem(SCHEME_KEY, name); }
      else { localStorage.removeItem(SCHEME_KEY); }
    } catch (e) { /* private mode */ }

    applyScheme(name);
  }

  function cycleTheme() {
    var next = THEMES[(THEMES.indexOf(currentTheme()) + 1) % THEMES.length];

    try { localStorage.setItem(THEME_KEY, next); } catch (e) { /* private mode */ }

    applyTheme(next);
  }

  /* Clear every field error inside a form. */
  function clearFieldErrors(form) {
    var errors = form.querySelectorAll('.field-error');
    for (var i = 0; i < errors.length; i++) {
      errors[i].textContent = '';
      errors[i].hidden = true;
    }
    var inputs = form.querySelectorAll('[aria-invalid]');
    for (var j = 0; j < inputs.length; j++) {
      inputs[j].removeAttribute('aria-invalid');
    }
  }

  /*
   * Put a 422's `fields` next to the inputs they name.
   *
   * THE SERVER'S KEY NAMES THE MESSAGE SLOT (`weight` → `weight-error`), and
   * the INPUT is found by its `name` rather than its id. The triage dialog
   * prefixes its ids (`v-weight`) to avoid colliding with the register form,
   * and an id-only lookup silently found nothing there — so the message
   * appeared but the box was never marked invalid, and `firstInvalid()` had
   * nothing to scroll to. The name attribute is the field's real identity on
   * a form; the id is a document-wide handle that may have to be unique for
   * reasons the server knows nothing about.
   *
   * An unmatched key is RETURNED rather than swallowed, so the caller can
   * still show it somewhere instead of the person seeing nothing.
   */
  function applyFieldErrors(fields) {
    var orphans = [];
    Object.keys(fields || {}).forEach(function (key) {
      var slot = $(key + '-error');
      var input = $(key) || document.querySelector('[name="' + key + '"]');
      if (slot) {
        slot.textContent = fields[key];
        slot.hidden = false;
        if (input) { input.setAttribute('aria-invalid', 'true'); }
      } else {
        orphans.push(fields[key]);
      }
    });
    return orphans;
  }

  /*
   * SHOW AND HIDE A DIALOG, ONCE.
   *
   * The <dialog> fallback is not decoration: showModal() is unsupported on
   * older WebViews, and this console runs on whatever browser the hospital's
   * machines have. Without the attribute fallback the dialog simply never
   * appears and the button looks dead.
   */
  function openDialog(dialog) {
    if (typeof dialog.showModal === 'function') { dialog.showModal(); }
    else { dialog.setAttribute('open', 'open'); }
  }

  function closeDialog(dialog) {
    if (typeof dialog.close === 'function' && dialog.open) { dialog.close(); }
    else { dialog.removeAttribute('open'); }
  }

  function firstInvalid(form) {
    return form.querySelector('[aria-invalid="true"]');
  }

  /* ── Signing in ───────────────────────────────────────────────────────── */

  function deviceTag() {
    var tag = localStorage.getItem(DEVICE_KEY);
    if (!tag) {
      tag = Math.random().toString(16).slice(2, 6);
      try { localStorage.setItem(DEVICE_KEY, tag); } catch (e) { /* private mode */ }
    }
    return tag;
  }

  function signIn(event) {
    event.preventDefault();

    var form = $('signin-form');
    var button = $('signin-button');
    var box = $('signin-notice');
    var username = $('username').value.trim();
    var password = $('password').value;

    clearFieldErrors(form);

    if (!username || !password) {
      if (!username) { applyFieldErrors({ username: 'Enter your username.' }); }
      if (!password) { applyFieldErrors({ password: 'Enter your password.' }); }
      var bad = firstInvalid(form);
      if (bad) { bad.focus(); }
      return;
    }

    button.disabled = true;
    button.textContent = 'Signing in…';

    /*
     * A FIRST SIGN-IN ON A NEW NODE DOWNLOADS THE WHOLE BRANCH before it
     * returns, and that can take a while. Saying so up front is the difference
     * between waiting and reloading the page half way through.
     */
    notice(box, 'busy',
      'Checking your password with the hospital cloud. If this node is new it will '
      + 'download this branch’s records now, which happens once and can take a minute.');

    api('POST', '/auth/login', {
      username: username,
      password: password,
      clientName: 'Web console (' + deviceTag() + ')'
    }).then(function (result) {
      $('password').value = '';
      state.token = result.token || '';
      try { sessionStorage.setItem(TOKEN_KEY, state.token); } catch (e) { /* private mode */ }

      enterConsole(result.user, result.sync, result);
    }).catch(function (error) {
      button.disabled = false;
      button.textContent = 'Sign in';

      if (error.status === 422 && error.fields) {
        show(box, false);
        var orphans = applyFieldErrors(error.fields);
        if (orphans.length) { notice(box, 'bad', orphans.join(' ')); }
        var invalid = firstInvalid(form);
        if (invalid) { invalid.focus(); }
        return;
      }

      /*
       * 503 IS NOT THE USER'S FAULT and must not read like a rejected password.
       * It is the cloud being unreachable, or this node never having been paired
       * with one; the node's own message says which, so it is passed through.
       */
      notice(box, error.status === 503 ? 'warn' : 'bad', error.message, error.requestId);

      if (error.status === 401) { $('password').focus(); }
    });
  }

  /* ── Patients this console has just dealt with ────────────────────────
   *
   * THE COMMONEST SEARCH ON A RECEPTION DESK is for somebody registered twenty
   * minutes ago who has come back from the lab — and on this branch, typing
   * their name returns five people with the same one. Find was a bare box with
   * nothing in it until you typed.
   *
   * sessionStorage, NOT localStorage, and that is a deliberate difference from
   * the colour scheme. This is PATIENT DATA on a shared reception machine: it
   * must die with the tab exactly as the token does, not sit there for the next
   * shift to read. It is also cleared on sign-out.
   */
  var RECENT_KEY = 'hms.recent';
  var RECENT_MAX = 8;

  function recentPatients() {
    try { return JSON.parse(sessionStorage.getItem(RECENT_KEY) || '[]') || []; }
    catch (e) { return []; }
  }

  function rememberPatient(patient) {
    if (!patient || !patient.id) { return; }

    var keep = {
      id: patient.id,
      fullName: patient.fullName,
      patientNo: patient.patientNo,
      sex: patient.sex,
      ageYears: patient.ageYears,
      dob: patient.dob,
      phone: patient.phone
    };

    var list = recentPatients().filter(function (p) { return p.id !== keep.id; });
    list.unshift(keep);

    try { sessionStorage.setItem(RECENT_KEY, JSON.stringify(list.slice(0, RECENT_MAX))); }
    catch (e) { /* private mode, or full */ }
  }

  function forgetPatients() {
    try { sessionStorage.removeItem(RECENT_KEY); } catch (e) { /* ignore */ }
  }

  function renderRecent() {
    var box = clear($('find-recent'));

    /* Only when the box is empty — a search result must never be sitting above
       a list of unrelated people. */
    if (($('term').value || '').trim()) { show(box, false); return; }

    var list = recentPatients();
    if (!list.length) { show(box, false); return; }

    show(box, true);
    box.appendChild(el('div', 'recent-head', 'Seen at this desk'));

    var rows = el('div', 'rows');
    list.forEach(function (patient) { rows.appendChild(patientRow(patient)); });
    box.appendChild(rows);
  }

  /* ── Which hospital this machine belongs to ───────────────────────────
   *
   * THE SIGN-IN CARD SAID "Hospital branch node", which is what this program
   * is called by the people who write it. The person signing in works at a
   * named hospital, at one named branch, and seeing both is also how they know
   * they are at the right machine — a real question on a site with a reception
   * desk and three ward stations.
   *
   * CACHED, because the names arrive with the login response and the card is
   * drawn before anybody has logged in. A hospital's name is not a credential
   * and not patient data, so localStorage is the right place: it survives the
   * tab closing, which is the whole point.
   */
  var WHERE_KEY = 'hms.where';

  /*
   * One block of the hospital's settings, as the cloud sent them.
   *
   * settings.<key> is a JSON STRING on the wire and not an object — the cloud
   * stores one blob per settings key — so every reader has to parse. A missing
   * key, a malformed blob and an older cloud that never sent it all have to
   * come back as {} rather than throw: this runs on the sign-in path, which is
   * the one action nobody at a reception desk can work around.
   */
  function settingBlock(login, key) {
    try {
      var raw = login && login.settings && login.settings[key];

      if (!raw) { return {}; }

      return (typeof raw === 'string' ? JSON.parse(raw) : raw) || {};
    } catch (e) {
      return {};
    }
  }

  function rememberWhere(login) {
    if (!login) { return; }

    /* ── THE SHORT NAME, AND THE FULL ONE ONLY AS A FALLBACK ──────────────
     *
     * Item 10 of the 20 December change requests: the sidebar read the generic
     * word "Hospital" because the only name the settings held was the legal
     * one — "Red Sea Specialized Medical Service" — which in a 232px menu
     * wraps to three lines or is cut mid-word.
     *
     * `hospital.short` is the cloud's own fallback chain already: it returns
     * the full name when no short one is set, so the `|| .name` below fires
     * only for a deployment whose plugin predates v1.9.0. The FULL name still
     * goes on a receipt and an invoice, where it is a legal identity — see
     * DocumentBuilder, which reads it directly and not from here.
     */
    var block = settingBlock(login, 'hospital');
    var hospital = block.short || block.name || '';

    var branch = (login.branch && login.branch.name) || '';
    var where = [hospital, branch].filter(Boolean).join(' \u2014 ');

    if (!where) { return; }

    try { localStorage.setItem(WHERE_KEY, where); } catch (e) { /* private mode */ }

    showWhere(where);
  }

  function showWhere(where) {
    var title = $('signin-title');
    var sub = $('signin-where');
    if (!title || !sub) { return; }

    if (!where) { return; }

    var parts = where.split(' \u2014 ');
    title.textContent = parts[0] || 'Hospital branch';

    if (parts.length > 1) {
      sub.textContent = parts.slice(1).join(' \u2014 ');
      show(sub, true);
    }
  }

  function restoreWhere() {
    var saved;
    try { saved = localStorage.getItem(WHERE_KEY) || ''; } catch (e) { saved = ''; }
    showWhere(saved);
  }

  /* ── Entering and leaving the console ─────────────────────────────────── */

  function enterConsole(user, hydration, login) {
    state.user = user || null;
    state.permissions = (user && user.permissions) || {};

    applyPermissions();

    /*
     * THE TREE IS FETCHED, NOT BUILT HERE, and that is the point of it.
     *
     * The node decides which of the eighty-eight screens this person's roles
     * open, checking the same module-and-level pair the cloud declares. Building
     * it in the browser from `state.permissions` would put the rule in two
     * places, and the browser's copy is the one an inspector can edit.
     */
    loadNav();

    /* On a wide screen the tree is simply part of the window. On a narrow one it
       starts closed, behind its handle. */
    sideOpen(false);

    $('branch-code').textContent = (user && user.branchCode) || '··';
    rememberWhere(login);
    rememberScheme(login);
    renderWhoami(user);
    $('whoami').title = user
      ? (user.fullName || user.username) + ((user.roles && user.roles.length)
          ? ' — ' + user.roles.join(', ')
          : '')
      : '';

    show($('signin'), false);
    show($('app'), true);

    $('signin-button').disabled = false;
    $('signin-button').textContent = 'Sign in';
    show($('signin-notice'), false);

    /*
     * The hydration report is only worth showing when it SAYS something: a
     * first sync that pulled records, or errors on a later one. A silent
     * top-up is not news.
     */
    if (hydration) {
      if (hydration.wasFirstSync) {
        toast('good', 'This node downloaded ' + (hydration.pulled || 0)
          + ' record(s) for your branch.'
          + (hydration.hasMore ? ' More are still coming; it will keep going in the background.' : ''));
      }
      if (hydration.errors && hydration.errors.length) {
        toast('bad', 'You are signed in, but syncing reported: ' + hydration.errors.join('; '));
      }
    }

    if (user && user.mustChangePassword) {
      /*
       * Flagged, not acted on. This node holds no password hash and has no
       * action that could change one — that is the cloud's, permanently — so
       * the honest thing is to say where to do it.
       */
      toast('bad', 'Your password must be changed. Do it on the hospital cloud; '
        + 'it cannot be changed from this branch console.');
    }

    /*
     * THE CLOCK WARNING IS ON THE LOGIN RESULT, NOT ON THE HYDRATION REPORT.
     * It is the node's clock measured against the cloud's Date header during
     * the sign-in exchange — the one moment this node has an authoritative
     * time to compare itself with, since it may be offline for the rest of the
     * day. A node whose clock is hours out dates every row it writes wrongly,
     * and nothing downstream can tell.
     */
    if (login && login.clockWarning) {
      showClockBanner(login.clockWarning);
    }

    /*
     * The server's own idle window, read ONCE from the token's expiry. The
     * server touches the session on every request, so warning at a fraction of
     * this and resetting on activity tracks the real deadline without this
     * console having to be told the setting.
     */
    var window_ = login ? minutesUntil(login.expiresAt) : 0;
    state.idle.minutes = window_ > 0 ? window_ : 15;

    goTo(may('visits', 'view') ? 'queues' : 'node');
    refreshNode();
    startPolling();
    startIdleWatch();
  }

  /*
   * Draw only what this person may reach — UI-2.
   *
   * A HIDDEN TAB IS NOT A LOCKED DOOR, and the distinction matters for reading
   * this code: the service refuses the action again whatever the console drew.
   * What this buys is that nobody is offered a screen that answers 403, which
   * is the thing that makes staff believe the system is broken.
   */
  /* WHO IS SIGNED IN, AND AS WHAT. Initials in a circle, the name, and the
     roles underneath: at a shared reception desk the first question is whose
     session this is. */
  function renderWhoami(user) {
    var host = clear($('whoami'));
    if (!user) { return; }

    var name = user.fullName || user.username || '';
    var initials = name.split(/\s+/).filter(Boolean).slice(0, 2)
      .map(function (part) { return part.charAt(0).toUpperCase(); }).join('');
    var roles = (user.roles || []).map(function (role) {
      return role.charAt(0).toUpperCase() + role.slice(1).replace(/_/g, ' ');
    });

    host.appendChild(el('span', 'avatar', initials || '?')).setAttribute('aria-hidden', 'true');
    var text = host.appendChild(el('span', 'who-text'));
    text.appendChild(el('span', 'who-name', name));
    if (roles.length) {
      text.appendChild(el('span', 'who-role', roles.length > 2
        ? roles.slice(0, 2).join(', ') + ' +' + (roles.length - 2)
        : roles.join(', ')));
    }
  }

  function applyPermissions() {
    var allowed = {
      queues: may('visits', 'view'),
      register: may('patients', 'create'),
      find: may('patients', 'view'),

      /* ALWAYS. "This node" is this machine's own health, not a module of the
         hospital system — and the one person standing in front of it at eight
         in the morning has to be able to see that it has not synced since
         Tuesday whatever their role is. The Sync now BUTTON is gated. */
      node: true
    };

    document.querySelectorAll('#tabs .tab').forEach(function (tab) {
      show(tab, allowed[tab.getAttribute('data-view')] !== false);
    });

    show($('sync-now'), may('sync', 'all'));
  }

  function showClockBanner(sentence) {
    $('clock-banner-text').textContent = sentence;
    show($('clock-banner'), true);
  }

  function signedOut(message) {
    stopPolling();
    stopIdleWatch();
    state.permissions = {};
    state.token = '';
    state.user = null;
    state.patient = null;
    try { sessionStorage.removeItem(TOKEN_KEY); } catch (e) { /* ignore */ }
    forgetPatients();

    clear($('side-tree'));
    sideOpen(false);

    show($('app'), false);
    show($('signin'), true);

    var button = $('signin-button');
    button.disabled = false;
    button.textContent = 'Sign in';

    if (message) { notice($('signin-notice'), 'warn', message); }
    else { show($('signin-notice'), false); }

    $('username').focus();
  }

  function signOut() {
    var token = state.token;

    /* Cleared locally FIRST, so the console never stays open on a session the
       person believes they ended — even if telling the node fails. */
    state.token = '';
    try { sessionStorage.removeItem(TOKEN_KEY); } catch (e) { /* ignore */ }

    if (token) {
      fetch(API + '/auth/logout', {
        method: 'POST',
        headers: { Authorization: 'Bearer ' + token },
        cache: 'no-store'
      }).catch(function () { /* logout is idempotent; nothing to recover */ });
    }

    signedOut('');
  }


  /* ── Every other screen the hospital has ──────────────────────────────────
   *
   * NOTHING BELOW KNOWS WHAT A WARD IS. The node serves a declaration — which
   * sections exist, which screens this person's roles may open, which columns a
   * list has, which fields a form asks for — and this draws it. Eighty-eight
   * screens and two hundred and forty-nine actions, and the hospital's own words
   * for all of them come down the wire.
   *
   * THAT IS NOT CLEVERNESS, IT IS THE ONLY SAFE SHAPE. Hand-writing eighty-eight
   * views against a cloud that keeps changing means eighty-eight places to drift
   * out of step with it, and the drift is silent: a column renamed in the cloud
   * shows here as a blank cell, not an error. A generic renderer is either right
   * about all of them or visibly wrong about one.
   */

  /* The screen currently open, and where in it. Reset whenever the screen
     changes, because a page number from a list of eight hundred nominations
     carried onto a list of four wards is an empty page nobody asked for. */
  var screenState = { id: '', label: '', page: 1, size: 50, q: '', voided: false, kind: 'list', args: {} };
  var recordState = { screen: '', id: '' };
  var formState = { key: '', id: '', after: null };

  function loadNav() {
    return api('GET', '/console/nav').then(function (nav) {
      renderNav(nav && nav.sections ? nav.sections : []);

      /* AFTER THE TREE, NOT BEFORE IT. The badge hangs off the Alerts row, so
         a count that arrived first would have had nowhere to go — and the
         poll is twenty seconds away. */
      alertState.seen = null;

      return refreshAlerts(true);
    }).catch(function (error) {
      /* NOT A TOAST. The tree failing is not an event, it is a console with no
         way to most of itself, and it has to say so where the tree would be. */
      var tree = clear($('side-tree'));
      notice(tree.appendChild(el('div', 'notice')), 'bad', error.message, error.requestId);
    });
  }

  /*
   * THE MENU IS THIS PERSON'S WORK, NOT THE HOSPITAL'S MAP.
   *
   * The node marks each section `own` when it is Overview, Messages, or a
   * department this person writes in. Everything else is a department they
   * may only look at, and listing those beside their own work made a cashier
   * scroll past the ward, the theatre and the blood bank to find Bills. They
   * stay one switch away, at the bottom, remembered per machine.
   */
  var OTHERS_KEY = 'hms.nav.others';

  function showingOthers() {
    try { return localStorage.getItem(OTHERS_KEY) === '1'; } catch (e) { return false; }
  }

  function navGroup(section) {
    var group = el('details', 'side-group');
    group.setAttribute('data-section', section.id || '');
    var summary = el('summary', null, section.label || section.id);
    group.appendChild(summary);

    (section.items || []).forEach(function (item) {
      var link = el('button', 'side-link', item.label || item.id);
      link.type = 'button';
      link.setAttribute('data-screen', item.id);
      if (item.about) { link.title = item.about; }

      /* READ-ONLY IS SAID, NOT IMPLIED. A role that can open the pharmacy but
         not dispense from it should learn that from the tree rather than from
         a form with no Save button. */
      /* Only on lists: a dashboard or a page of figures is read by everyone,
         and a tag on it says nothing. */
      if (item.mayWrite === false && (!item.kind || item.kind === 'list')) {
        link.appendChild(el('span', 'ro', 'view only'));
      }

      group.appendChild(link);
    });

    return group;
  }

  function renderNav(sections) {
    var tree = clear($('side-tree'));

    if (!sections.length) {
      tree.appendChild(el('p', 'empty', 'Your roles do not open any of these screens.'));
      return;
    }

    var own = sections.filter(function (s) { return s.own !== false; });
    var others = sections.filter(function (s) { return s.own === false; });

    /* A filter over the menu: typing "bill" is quicker than remembering which
       department Bills lives in. */
    var search = el('input', 'side-search');
    search.type = 'search';
    search.id = 'side-search';
    search.placeholder = 'Find a screen\u2026';
    search.setAttribute('aria-label', 'Find a screen');
    search.autocomplete = 'off';
    tree.appendChild(search);

    var mine = el('div', 'side-mine');
    own.forEach(function (section, index) {
      var group = navGroup(section);
      if (index === 0) { group.open = true; }
      mine.appendChild(group);
    });
    tree.appendChild(mine);

    var rest = null;
    var toggle = null;

    if (others.length) {
      rest = el('div', 'side-others');
      rest.appendChild(el('p', 'side-note', 'Other departments \u2014 view only'));
      others.forEach(function (section) { rest.appendChild(navGroup(section)); });
      show(rest, showingOthers());
      tree.appendChild(rest);

      toggle = el('button', 'side-toggle');
      toggle.type = 'button';
      toggle.id = 'side-others-toggle';
      var label = function () {
        toggle.textContent = rest.hidden ? 'Show other departments (' + others.length + ')' : 'Hide other departments';
        toggle.setAttribute('aria-expanded', rest.hidden ? 'false' : 'true');
      };
      label();
      toggle.addEventListener('click', function () {
        show(rest, rest.hidden);
        try { localStorage.setItem(OTHERS_KEY, rest.hidden ? '0' : '1'); } catch (e) { /* private window */ }
        label();
      });
      tree.appendChild(toggle);
    }

    var none = el('p', 'empty side-none', 'No screen by that name.');
    show(none, false);
    tree.appendChild(none);

    search.addEventListener('input', function () {
      var term = search.value.trim().toLowerCase();
      var hits = 0;

      tree.querySelectorAll('.side-group').forEach(function (group) {
        var any = false;
        group.querySelectorAll('.side-link').forEach(function (link) {
          var match = !term || link.textContent.toLowerCase().indexOf(term) >= 0
            || (group.firstChild.textContent || '').toLowerCase().indexOf(term) >= 0;
          show(link, match);
          if (match) { any = true; hits++; }
        });
        show(group, any);
        if (term) { group.open = any; }
      });

      /* A search reaches the other departments too, whatever the switch says:
         someone typing a screen's name is asking for it. */
      if (rest) { show(rest, term ? true : showingOthers()); }
      if (toggle) { show(toggle, !term); }
      show(none, !!term && hits === 0);
    });
  }

  function sideOpen(open) {
    var side = $('side');
    var narrow = window.matchMedia('(max-width: 859px)').matches;

    show(side, open || !narrow);
    $('side-open').setAttribute('aria-expanded', open ? 'true' : 'false');

    show($('side-scrim'), open && narrow);
  }

  /* ── A list screen ─────────────────────────────────────────────────────── */

  function openScreen(id, label) {
    if (screenState.id !== id) {
      screenState = { id: id, label: label || '', page: 1, size: 50, q: '', voided: false, kind: 'list', args: {} };
      $('screen-q').value = '';
      $('screen-voided').checked = false;
    }

    goTo('screen');
    sideOpen(false);
    markOpenScreen(id);

    return refreshScreen();
  }

  function markOpenScreen(id) {
    document.querySelectorAll('#side-tree .side-link').forEach(function (link) {
      var on = link.getAttribute('data-screen') === id;
      if (on) {
        link.setAttribute('aria-current', 'page');

        /* OPEN THE GROUP THE SCREEN IS IN. Arriving by any route other than a
           click — a reload, a crumb, a back — would otherwise leave the current
           screen marked inside a collapsed section nobody can see. */
        var group = link.closest('.side-group');
        if (group) { group.open = true; }

        /* A screen opened from elsewhere (a tile, a crumb) may live in another
           department; its row must be on screen while it is the open one. */
        var others = link.closest('.side-others');
        if (others) { others.hidden = false; }
      } else {
        link.removeAttribute('aria-current');
      }
    });
  }

  function refreshScreen() {
    var id = screenState.id;
    if (!id) { return Promise.resolve(); }

    var query = '?page=' + screenState.page + '&size=' + screenState.size;
    if (screenState.q) { query += '&q=' + encodeURIComponent(screenState.q); }
    if (screenState.voided) { query += '&voided=true'; }
    Object.keys(screenState.args).forEach(function (key) {
      if (screenState.args[key]) { query += '&' + key + '=' + encodeURIComponent(screenState.args[key]); }
    });

    var body = clear($('screen-body'));
    body.appendChild(el('p', 'empty', 'Loading…'));

    return api('GET', '/console/screens/' + encodeURIComponent(id) + query)
      .then(function (view) {
        if (screenState.id !== id) { return; }
        renderScreen(view);

        /* READING THE LIST IS WHAT CLEARS THE BADGE, so the console must not
           wait up to twenty seconds to notice. Marking one read re-runs this
           and the count follows it down. */
        if (id === 'notifications') { showAlertCount(view.total || 0); }
      })
      .catch(function (error) {
        if (screenState.id !== id) { return; }
        var slot = clear($('screen-body'));
        notice(slot.appendChild(el('div', 'notice')), 'bad', error.message, error.requestId);
        show($('screen-pager'), false);
      });
  }

  /* MY TILL OFFERS WHAT CAN BE DONE NOW: "Open my till" while none is open,
     "Close my till" while one is. Both at once asked the cashier to know
     which state the till was in, which is the thing the screen is for. */
  function tillOffers(view) {
    if (view.screen !== 'till' || !view.facts) { return view.actions; }

    var open = !!view.facts.reconciliation;

    return (view.actions || []).filter(function (offer) {
      if (offer.key === 'shift.open') { return !open; }
      if (offer.key === 'shift.close') { return open; }
      return true;
    });
  }

  function renderScreen(view) {
    screenState.label = view.label || screenState.id;
    $('screen-title').textContent = screenState.label;

    var about = $('screen-about');
    about.textContent = view.about || '';
    show(about, !!view.about);

    renderOffers($('screen-actions'), tillOffers(view), null, refreshScreen);

    /* A SCREEN OF FIGURES HAS NOTHING TO SEARCH AND NOTHING TO VOID. Leaving
       the box up over a till total invites a search that can only ever answer
       the same three numbers. */
    screenState.kind = view.kind || 'list';
    var figures = screenState.kind !== 'list';
    show($('screen-search-row'), !figures);
    show($('screen-voided-row'), !figures);
    renderPeriod(figures ? view : null);

    if (figures) {
      var slot = clear($('screen-body'));
      show($('screen-pager'), false);
      show($('screen-omitted'), false);

      if (screenState.kind === 'dashboard') { renderDashboard(view.facts || {}, slot); }
      else { renderFacts(view.facts, slot, view.links || {}, view.empty); }

      return;
    }

    var body = clear($('screen-body'));
    var rows = view.rows || [];

    if (!rows.length) {
      body.appendChild(el('p', 'empty', view.empty || 'Nothing here yet.'));
      show($('screen-pager'), false);
    } else {
      body.appendChild(grid(rows, view.screen, screenState.kind !== 'facts', view.columns));
      renderPager(view);
    }

    /* A COLUMN THE CLOUD SHOWS AND THIS NODE CANNOT. Said plainly, under the
       list, because a clerk comparing this screen with the cloud's needs to
       know the difference is the node's and not the record's. */
    var omitted = $('screen-omitted');
    if (view.omitted && view.omitted.length) {
      omitted.textContent = 'Not shown on this node: ' + view.omitted.join(', ') + '.';
      show(omitted, true);
    } else {
      show(omitted, false);
    }
  }

  /* ── A screen of figures ─────────────────────────────────────────────── */

  /*
   * THE PERIOD A SCREEN OF FIGURES COVERS, AS THE SERVER SAYS IT.
   *
   * `period` names the arguments the screen takes (`date`, or `from` and `to`)
   * and `args` the values it actually used, defaults included — so the boxes
   * open showing "today" rather than empty boxes that mean today without
   * saying so.
   */
  function renderPeriod(view) {
    var form = clear($('screen-period'));
    var names = view && view.period ? view.period : [];

    if (!names.length) { show(form, false); return; }

    names.forEach(function (name) {
      var id = 'screen-period-' + name;
      var wrap = el('label', 'period-field', PERIOD_WORDS[name] || heading(name));
      var input = el('input');

      input.type = 'date';
      input.id = id;
      input.name = name;
      input.value = (view.args && view.args[name]) || '';
      wrap.setAttribute('for', id);
      wrap.appendChild(input);
      form.appendChild(wrap);
    });

    var apply = el('button', 'btn', 'Show');
    apply.type = 'submit';
    form.appendChild(apply);

    form.onsubmit = function (event) {
      event.preventDefault();
      names.forEach(function (name) { screenState.args[name] = $('screen-period-' + name).value; });
      refreshScreen();
    };

    show(form, true);
  }

  var PERIOD_WORDS = { date: 'Day', from: 'From', to: 'To', period: 'Month' };

  /*
   * ONE BAG OF FIGURES, DRAWN THE WAY THE CLOUD DRAWS IT.
   *
   * Numbers become tiles across the top, words a ruled property grid, and every
   * list or object hanging off the payload its own titled block underneath —
   * the same three-way split as the cloud's RenderFacts, so a manager who reads
   * the till on both sees one layout. Every value goes in through textContent.
   */
  function renderFacts(doc, into, links, empty) {
    if (doc === null || doc === undefined || (typeof doc === 'object' && !Array.isArray(doc) && !Object.keys(doc).length)) {
      into.appendChild(el('p', 'empty', empty || 'Nothing recorded.'));
      return;
    }

    if (Array.isArray(doc)) { factList(doc, into, empty); return; }

    var numbers = [];
    var words = [];
    var nested = [];

    Object.keys(doc).forEach(function (key) {
      var value = doc[key];

      /* IDS ARE HOW THINGS ARE FOUND, NOT SOMETHING TO READ. */
      if (key === 'id' || key === 'branchId' || key === 'shiftId' || /_id$/.test(key)) { return; }

      if (value !== null && typeof value === 'object') { nested.push(key); }
      else if (typeof value === 'number' && !/^(is|has)_/.test(key)) { numbers.push(key); }
      else { words.push(key); }
    });

    if (numbers.length) {
      var tiles = el('div', 'tiles tiles-figures');
      numbers.forEach(function (key) { tiles.appendChild(figureTile(doc[key], heading(key), links[key])); });
      into.appendChild(tiles);
    }

    if (words.length) {
      var dl = el('dl', 'facts');
      words.forEach(function (key) {
        var row = el('div', 'fact');
        row.appendChild(el('dt', null, heading(key)));
        row.appendChild(el('dd', null, cellText(doc[key])));
        dl.appendChild(row);
      });
      into.appendChild(dl);
    }

    nested.forEach(function (key) {
      var value = doc[key];
      var block = el('section', 'facts-block');
      block.appendChild(el('h3', null, heading(key) + (Array.isArray(value) ? ' (' + value.length + ')' : '')));
      renderFacts(value, block, {}, 'Nothing recorded.');
      into.appendChild(block);
    });
  }

  function factList(rows, into, empty) {
    if (!rows.length) { into.appendChild(el('p', 'empty', empty || 'Nothing recorded.')); return; }

    if (rows[0] !== null && typeof rows[0] === 'object') {
      /* A ROW THAT CARRIES ITS OWN LIST — a morbidity chapter and its codes —
         is a titled block with its own table, not a cell of JSON. Its words
         make the title; its list is drawn under it. */
      var nests = rows.some(function (row) {
        return Object.keys(row).some(function (key) { return row[key] !== null && typeof row[key] === 'object'; });
      });

      if (!nests) {
        into.appendChild(grid(rows, null, false, null));
        return;
      }

      rows.forEach(function (row) {
        var block = el('section', 'facts-block');
        var title = [];
        var inner = {};

        Object.keys(row).forEach(function (key) {
          var value = row[key];
          if (value !== null && typeof value === 'object') { inner[key] = value; }
          else if (key !== 'id' && !/_id$/.test(key) && value !== null && value !== '') {
            title.push(typeof value === 'number' ? value.toLocaleString() + ' ' + heading(key).toLowerCase() : String(value));
          }
        });

        block.appendChild(el('h4', null, title.join(' · ')));
        Object.keys(inner).forEach(function (key) { factList(Array.isArray(inner[key]) ? inner[key] : [inner[key]], block); });
        into.appendChild(block);
      });

      return;
    }

    into.appendChild(el('p', null, rows.map(cellText).join(', ')));
  }

  /*
   * A FIGURE, AND WHERE IT LEADS. A `queue:` link opens that queue on the
   * Queues tab, which is where the node keeps the people behind the number.
   */
  function figureTile(value, caption, link, tone) {
    var linked = typeof link === 'string' && link.indexOf('queue:') === 0;
    var tile = el(linked ? 'button' : 'div', 'tile tile-figure' + (value === 0 ? ' is-idle' : '') + (tone ? ' is-' + tone : ''));

    tile.appendChild(el('span', 'n', typeof value === 'number' ? value.toLocaleString() : cellText(value)));
    tile.appendChild(el('span', 'q', caption));

    if (linked) {
      tile.type = 'button';
      tile.addEventListener('click', function () {
        state.queue = link.slice('queue:'.length);
        state.shown = PAGE;
        goTo('queues');
      });
    }

    return tile;
  }

  /*
   * THE DASHBOARD, IN THE CLOUD'S READING ORDER.
   *
   * Today, then who is waiting, then what needs attention, then the month,
   * then this till — each drawn only when the payload carries it, because the
   * payload is already shaped by role on the server. Anything not claimed here
   * still appears underneath, generically, so a panel added later shows up
   * rather than vanishing.
   */
  var LIVE_STATES = ['registered', 'waiting_triage', 'waiting_doctor', 'in_consultation',
    'waiting_lab', 'lab_done', 'waiting_payment', 'waiting_pharmacy'];

  function renderDashboard(doc, into) {
    var claimed = ['date', 'roles', 'shiftNow', 'today', 'patientsSeen', 'queues', 'staffOnShift',
      'month', 'debt', 'lowStock', 'shift', 'topMedicines', 'openShifts'];
    var today = doc.today || {};
    var queues = doc.queues || {};
    var debt = doc.debt || {};
    var month = doc.month || {};
    var shift = doc.shift || {};

    var stamp = [];
    if (doc.date) { stamp.push(doc.date); }
    if (doc.shiftNow && doc.shiftNow.type) { stamp.push(heading(doc.shiftNow.type) + ' shift'); }
    if (doc.roles && doc.roles.length) { stamp.push(doc.roles.map(heading).join(', ')); }
    if (stamp.length) { into.appendChild(el('p', 'screen-about', stamp.join(' · '))); }

    function block(title, tiles) {
      tiles = tiles.filter(Boolean);
      if (!tiles.length) { return null; }
      var section = el('section', 'facts-block');
      section.appendChild(el('h3', null, title));
      var box = el('div', 'tiles tiles-figures');
      tiles.forEach(function (tile) { box.appendChild(tile); });
      section.appendChild(box);
      into.appendChild(section);
      return section;
    }

    function has(value) { return typeof value === 'number'; }

    var live = LIVE_STATES.filter(function (s) { return has(queues[s]); });
    var waiting = live.length ? live.reduce(function (sum, s) { return sum + queues[s]; }, 0) : null;

    block('Today', [
      has(today.total) ? figureTile(today.total, 'Taken today') : null,
      has(doc.patientsSeen) ? figureTile(doc.patientsSeen, 'Patients seen') : null,
      waiting !== null ? figureTile(waiting, 'Waiting now') : null,
      has(doc.staffOnShift) ? figureTile(doc.staffOnShift, 'Staff signed in') : null
    ]);

    block('Waiting', live.map(function (s) { return figureTile(queues[s], label(s), 'queue:' + s); }));

    if (has(debt.total)) {
      block('Needs attention', [
        figureTile(debt.total, 'Outstanding', null, debt.total > 0 ? 'due' : null),
        has(debt.bills) ? figureTile(debt.bills, debt.bills === 1 ? 'Unpaid bill' : 'Unpaid bills') : null,
        has(doc.lowStock) ? figureTile(doc.lowStock, 'Medicines running out', null, doc.lowStock > 0 ? 'due' : null) : null
      ]);
    }

    if (Object.keys(month).length) {
      var monthBlock = block('This month', [
        has(month.revenue) ? figureTile(month.revenue, 'Revenue') : null,
        has(month.expenses) ? figureTile(month.expenses, 'Expenses') : null,
        has(month.profit) ? figureTile(month.profit, 'Profit') : null,
        has(month.medicineMargin) ? figureTile(month.medicineMargin, 'Medicine margin') : null
      ]);
      if (monthBlock && month.byCategory) { monthBlock.appendChild(bars(month.byCategory)); }
    }

    if (Object.keys(shift).length) {
      block('This till', [
        has(shift.cash) ? figureTile(shift.cash, 'Cash taken') : null,
        has(shift.paidOut) ? figureTile(shift.paidOut, 'Paid out') : null,
        shift.summary && has(shift.summary.total) ? figureTile(shift.summary.total, 'Billed') : null
      ]);
    }

    [['topMedicines', 'Best selling medicines'], ['openShifts', 'Tills open now']].forEach(function (pair) {
      var rows = doc[pair[0]];
      if (!rows || !rows.length) { return; }
      var section = el('section', 'facts-block');
      section.appendChild(el('h3', null, pair[1] + ' (' + rows.length + ')'));
      factList(rows, section);
      into.appendChild(section);
    });

    var rest = {};
    Object.keys(doc).forEach(function (key) {
      if (claimed.indexOf(key) < 0) { rest[key] = doc[key]; }
    });
    if (Object.keys(rest).length) { renderFacts(rest, into, {}, ''); }

    if (!into.querySelector('.facts-block, .tiles, .facts')) {
      into.appendChild(el('p', 'empty', 'Nothing to show for today yet.'));
    }
  }

  /* A split as bars, proportional to the largest value: which line earned most. */
  function bars(values) {
    var rows = Object.keys(values).map(function (key) { return [key, Number(values[key]) || 0]; })
      .sort(function (a, b) { return b[1] - a[1]; });
    var top = rows.reduce(function (max, row) { return Math.max(max, row[1]); }, 0);
    var box = el('div', 'bars');

    rows.forEach(function (row) {
      var line = el('div', 'bar-row');
      var track = el('span', 'bar-track');
      var fill = el('span', 'bar-fill');

      fill.style.width = top > 0 ? Math.round((row[1] / top) * 100) + '%' : '0%';
      track.appendChild(fill);
      line.appendChild(el('span', 'bar-label', heading(row[0])));
      line.appendChild(track);
      line.appendChild(el('span', 'bar-value', row[1].toLocaleString()));
      box.appendChild(line);
    });

    return box;
  }

  /*
   * A LIST, AS A REAL TABLE.
   *
   * The columns are whatever the row has, in the order the server sent them,
   * with `id` kept out of sight — it is how a row is opened, not something to
   * read. Every value goes in through textContent: these rows come from the
   * cloud and from other branches, so they are somebody else's typing twice
   * over.
   */
  function grid(rows, screen, openable, declared) {
    /*
     * THE COLUMNS THE CLOUD PUTS ON A ROW, IN ITS ORDER.
     *
     * Every column the table has was thirty-two of them on the patients list,
     * with `branch_id`, `rev` and `device_id` among them and a full name
     * squeezed to two letters a line. Those are sync bookkeeping, and nobody at
     * a desk has ever needed to read a revision number. The cloud already says
     * what belongs on a row — a pill, a title, some meta — and the server sends
     * that list down.
     *
     * A screen it has not said anything about still shows everything: too much
     * is recoverable, nothing is not. `is_voided` is always kept out, because it
     * is read to STYLE the row rather than to be one of its cells.
     */
    var columns = [];

    if (declared && declared.length) {
      declared.forEach(function (key) {
        if (key !== 'id' && key !== 'is_voided') { columns.push(key); }
      });
    }

    if (!columns.length) {
      rows.forEach(function (row) {
        Object.keys(row).forEach(function (key) {
          if (key !== 'id' && key !== 'is_voided' && columns.indexOf(key) < 0) { columns.push(key); }
        });
      });
    }

    /* Item 1: the Print button belongs ON the list, which is where a cashier
       works. `kind` is null for the ninety-six screens that print nothing, and
       the column is then not drawn at all. */
    var kind = printable(screen);

    var wrap = el('div', 'grid-wrap');
    var table = el('table', 'grid');
    var head = el('tr');

    columns.forEach(function (column) { head.appendChild(el('th', null, heading(column))); });

    if (kind) { head.appendChild(el('th', 'col-print', 'Print')); }

    table.appendChild(el('thead')).appendChild(head);

    var tbody = el('tbody');

    rows.forEach(function (row) {
      var tr = el('tr');

      if (row.is_voided) { tr.className = 'is-voided'; }

      columns.forEach(function (column) {
        var cell = el('td', typeof row[column] === 'number' ? 'num' : null, cellText(row[column]));
        tr.appendChild(cell);
      });

      if (kind && row.id) {
        var cell = el('td', 'col-print');

        /* A VOIDED ROW IS NOT REPRINTED. A receipt for a payment somebody
           reversed is a document the hospital has withdrawn, and handing one
           over is worse than having no button at all. */
        if (!row.is_voided) { cell.appendChild(printButton(kind, row.id, true)); }

        tr.appendChild(cell);
      }

      if (openable && row.id) {
        tr.setAttribute('tabindex', '0');
        tr.setAttribute('role', 'button');
        tr.addEventListener('click', function () { openRecord(screen, row.id); });
        tr.addEventListener('keydown', function (event) {
          if (event.key === 'Enter' || event.key === ' ') {
            event.preventDefault();
            openRecord(screen, row.id);
          }
        });
      }

      tbody.appendChild(tr);
    });

    table.appendChild(tbody);
    wrap.appendChild(table);

    return wrap;
  }

  /* A DOTTED HEAD NAME IS THE CLOUD'S BUNDLE, FLATTENED.

     The cloud's detail endpoints answer with a BUNDLE — `{visit: {...}, vitals:
     [...], bills: [...]}` — so the fields it puts at the top of a visit are
     named `visit.status`, `visit.patient_name`. This node answers one record and
     its panels separately, so the same field arrives as plain `status`.

     Before this, four record types (a visit, an ANC pregnancy, a DHIS2 return
     and a delivery) drew their whole heading block from `record['visit.status']`
     and friends, which is undefined here — so every field at the top of those
     records was an em dash under a label reading "Visit.status". The row had the
     values all along.

     The prefix is dropped rather than mapped, and only as a FALLBACK: a record
     that really does carry the dotted key keeps it, and a head name the cloud
     adds tomorrow with a prefix this node has never heard of still resolves to
     its own column. */
  function field(column) {
    var name = String(column);
    var dot = name.indexOf('.');

    return dot < 0 ? name : name.slice(dot + 1);
  }

  function valueOf(record, column) {
    if (record[column] !== undefined) { return record[column]; }

    return record[field(column)];
  }

  /* `patient_name` reads as a column of a database; "Patient name" reads as a
     column of a list. The server sends the former because it is the column. */
  /*
   * A column name as a heading, with the hospital's own word where it has one.
   *
   * `created_at` is the whole reason this table exists. Item 6 of the 20
   * December change requests put it on the patients, visits and alerts lists —
   * and "Created at" is wrong about all three. A patient was not created, they
   * were REGISTERED; a visit was not created, it was OPENED. One word true of a
   * patient, a visit and an alert alike is the one the cloud chose, and this is
   * that same word so the two consoles read alike.
   */
  var HEADINGS = {
    created_at: 'Recorded',
    updated_at: 'Changed',
    patient_no: 'Patient no.',
    visit_no: 'Visit no.',
    bill_no: 'Bill no.',
    doctor_name: 'Doctor',
    patient_name: 'Patient',
    dob: 'Date of birth'
  };

  function heading(column) {
    if (Object.prototype.hasOwnProperty.call(HEADINGS, column)) { return HEADINGS[column]; }

    /* The cloud's figures come in both spellings: `waiting_triage` from a
       column, `patientsSeen` from a service. Both read as words. */
    var words = String(column)
      .replace(/([a-z0-9])([A-Z])(?=[a-z])/g, function (m, before, upper) { return before + ' ' + upper.toLowerCase(); })
      .replace(/_/g, ' ')
      .trim();
    return words.charAt(0).toUpperCase() + words.slice(1);
  }

  /*
   * ── A STORED STAMP IS UTC, AND A CLINIC IS NOT ───────────────────────────
   *
   * Every timestamp this node writes is `YYYY-MM-DD HH:MM:SS` in UTC — see
   * LocalStore.Stamp — and so is every one the cloud syncs down. Printing it
   * raw puts a Kampala reception desk three hours in the past, which is
   * precisely the question item 6 was asked to answer: "so a doctor can tell
   * which patients are most recent". A list ordered newest-first whose dates
   * disagree with the wall clock is worse than no dates at all.
   *
   * MATCHED ON SHAPE, NOT ON THE COLUMN NAME. `SELECT t.*` means a column the
   * cloud adds tomorrow arrives without this file being touched, so a name
   * list would be permanently one migration behind. The pattern is the exact
   * stored format and nothing else: a free-text field that happened to contain
   * a date reads as text, because it would not match to the second.
   */
  var STAMP = /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/;

  function stampText(value) {
    var at = parseUtc(value);

    if (!at) { return String(value); }

    /* THE MACHINE'S OWN LOCALE AND ZONE. A branch node runs in the hospital it
       serves, so the browser's zone IS the hospital's, and no setting has to be
       carried down or kept in step for the date to be right. */
    var date = at.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: '2-digit' });
    var time = at.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });

    return date + ' ' + time;
  }

  function cellText(value) {
    if (value === null || value === undefined) { return '—'; }
    if (value === true) { return 'Yes'; }
    if (value === false) { return 'No'; }
    if (typeof value === 'object') { return JSON.stringify(value); }
    if (typeof value === 'string' && STAMP.test(value)) { return stampText(value); }
    return String(value);
  }

  function renderPager(view) {
    var total = view.total || 0;
    var size = view.size || screenState.size;
    var page = view.page || 1;
    var from = total ? ((page - 1) * size) + 1 : 0;
    var to = Math.min(page * size, total);

    $('screen-count').textContent = from + '–' + to + ' of ' + total;
    $('screen-prev').disabled = page <= 1;
    $('screen-next').disabled = to >= total;

    show($('screen-pager'), total > size || page > 1);
  }

  /* ── One record ────────────────────────────────────────────────────────── */

  function openRecord(screen, id) {
    recordState = { screen: screen, id: id };
    goTo('record');

    return refreshRecord();
  }

  function refreshRecord() {
    var screen = recordState.screen;
    var id = recordState.id;
    if (!screen || !id) { return Promise.resolve(); }

    var body = clear($('record-body'));
    body.appendChild(el('p', 'empty', 'Loading…'));

    return api('GET', '/console/screens/' + encodeURIComponent(screen) + '/' + encodeURIComponent(id))
      .then(function (view) {
        if (recordState.id !== id) { return; }
        renderRecord(view);
      })
      .catch(function (error) {
        if (recordState.id !== id) { return; }
        var slot = clear($('record-body'));
        notice(slot.appendChild(el('div', 'notice')), 'bad', error.message, error.requestId);
      });
  }

  function renderRecord(view) {
    $('record-title').textContent = view.title || 'Record';

    var crumb = clear($('record-crumb'));
    var back = el('button', 'btn-link', screenState.label || 'the list');
    back.type = 'button';
    back.addEventListener('click', function () { goTo('screen'); });
    crumb.appendChild(back);
    crumb.appendChild(el('span', null, '›'));
    crumb.appendChild(el('span', null, view.title || 'Record'));

    renderOffers($('record-actions'), view.actions, view.record && view.record.id, refreshRecord);

    /* AND BESIDE THE RECORD'S OWN ACTIONS, for somebody who has opened the
       bill to read it and now wants the paper. `renderOffers` has already
       cleared the box, so this appends rather than replacing. */
    var kind = printable(recordState.screen);

    if (kind && view.record && view.record.id && !view.record.is_voided) {
      $('record-actions').appendChild(printButton(kind, view.record.id, false));
    }

    var body = clear($('record-body'));

    /* THE HEAD IS THE FIELDS THE CLOUD PUTS AT THE TOP of this record type, in
       its order. Everything else about the row follows underneath, because a
       branch desk asking "what is this record" wants all of it. */
    var record = view.record || {};
    var head = (view.head && view.head.length) ? view.head : Object.keys(record);
    var card = el('div', 'card');
    var facts = el('dl', 'facts');

    head.forEach(function (column) {
      if (column === 'id') { return; }
      var fact = el('div', 'fact');
      fact.appendChild(el('dt', null, heading(field(column))));
      fact.appendChild(el('dd', null, cellText(valueOf(record, column))));
      facts.appendChild(fact);
    });

    card.appendChild(facts);
    body.appendChild(card);

    (view.panels || []).forEach(function (panel) {
      var block = el('div', 'card panel');
      block.appendChild(el('h3', null, panel.label || panel.id));

      if (panel.rows && panel.rows.length) {
        block.appendChild(grid(panel.rows, panel.id, false, panel.columns));
      } else {
        block.appendChild(el('p', 'empty', panel.empty || 'Nothing here.'));
      }

      body.appendChild(block);
    });
  }

  /* ── The actions a screen or a record offers ───────────────────────────── */

  function renderOffers(host, offers, id, after) {
    var box = clear(host);

    (offers || []).forEach(function (offer) {
      var button = el('button', 'btn' + (offer.supported ? '' : ' btn-quiet'), offer.title);
      button.type = 'button';

      /*
       * AN UNSUPPORTED ACTION IS SHOWN AND DISABLED, WITH THE REASON.
       *
       * Hiding it would leave a clerk hunting for a button the cloud console
       * has; a silent disabled button is worse again. Sixteen of these enter
       * line items as a grid and five import a file — work this node genuinely
       * cannot do on its own — and the sentence says so and says where it can
       * be done instead.
       */
      if (!offer.supported) {
        button.disabled = true;
        button.title = offer.unsupported || 'Not available on this node.';
        box.appendChild(button);
        return;
      }

      if (!id && offer.method !== 'POST') { button.disabled = true; }

      button.addEventListener('click', function () { openForm(offer.key, id, after); });
      box.appendChild(button);
    });

    show(host, (offers || []).length > 0);
  }

  /* ── A declared form ───────────────────────────────────────────────────── */

  function openForm(key, id, after) {
    formState = { key: key, id: id || '', after: after || null };

    /* THE RECORD GOES WITH THE REQUEST. An action that changes a row answers
       with that row's values, and the boxes below are filled from them. */
    var path = '/console/forms/' + encodeURIComponent(key)
      + (formState.id ? '?id=' + encodeURIComponent(formState.id) : '');

    return api('GET', path)
      .then(function (form) {
        renderForm(form);
        openDialog($('form-dialog'));

        var first = $('form-body').querySelector('input, select, textarea');
        if (first) { first.focus(); }
      })
      .catch(function (error) {
        toast('bad', error.message, error.requestId);
      });
  }

  function renderForm(form) {
    $('form-title').textContent = form.title || 'Form';
    $('form-submit').textContent = form.submit || 'Save';
    show($('form-notice'), false);

    var sub = $('form-sub');
    show(sub, false);

    var body = clear($('form-body'));
    var values = form.values || null;

    /*
     * WHAT A BOX LEFT EMPTY DOES, SAID WHERE IT IS READ.
     *
     * The writer changes only the columns it was sent, so emptying a filled box
     * and pressing save reports success and brings the old value straight back.
     * That is deliberate on an update — it is what lets a correction touch one
     * field — but it is indefensible to leave unsaid once the boxes arrive
     * already filled in.
     */
    if (values && form.keepsBlank) {
      sub.textContent = 'Showing what is recorded now. Change what is wrong and leave the rest '
        + 'alone — emptying a box keeps its current value rather than clearing it.';
      show(sub, true);
    }

    (form.groups || []).forEach(function (group) {
      if (group.label) { body.appendChild(el('h4', 'dialog-sub', group.label)); }

      (group.fields || []).forEach(function (field) {
        body.appendChild(formField(field, values));
      });
    });

    if (!body.firstChild) {
      body.appendChild(el('p', null, 'This asks for nothing — press ' + (form.submit || 'Save') + ' to do it.'));
    }
  }

  /*
   * ONE FIELD, FROM THE CLOUD'S OWN DECLARATION.
   *
   * The type decides the control, `required` decides the asterisk AND the
   * browser's own check, `max` is a length on text and a value on a number —
   * which is the cloud's convention and not an obvious one, so it is read the
   * way the server reads it rather than guessed.
   */
  function formField(field, values) {
    var wrap = el('div', 'field');
    var id = 'f-' + field.name;
    var current = (values && Object.prototype.hasOwnProperty.call(values, field.name))
      ? values[field.name]
      : null;

    var label = el('label', null, field.label || field.name);
    label.setAttribute('for', id);
    if (!field.required) { label.appendChild(el('span', 'opt', ' (optional)')); }
    wrap.appendChild(label);

    var input;

    if (field.type === 'select') {
      input = el('select');
      input.appendChild(el('option', null, field.required ? 'Choose…' : '—'))
        .value = '';

      Object.keys(field.options || {}).forEach(function (value) {
        var option = el('option', null, field.options[value]);
        option.value = value;
        input.appendChild(option);
      });
    } else if (field.type === 'textarea') {
      input = el('textarea');
      input.rows = 3;
      if (field.max) { input.maxLength = field.max; }
    } else if (field.type === 'checkbox') {
      input = el('input');
      input.type = 'checkbox';
      wrap.className = 'field-check';
    } else {
      input = el('input');
      input.type = inputType(field.type);
      input.autocomplete = 'off';

      if (field.type === 'number' || field.type === 'decimal') {
        if (field.min !== null && field.min !== undefined) { input.min = field.min; }
        if (field.max !== null && field.max !== undefined) { input.max = field.max; }
        if (field.type === 'decimal') { input.step = 'any'; }
      } else if (field.max) {
        input.maxLength = field.max;
      }
    }

    input.id = id;
    input.name = field.name;
    if (field.required) { input.required = true; }

    /*
     * THE VALUE GOES ON LAST, after the control exists and its options are in
     * it — a select ignores a value set before the matching option is there,
     * and would silently fall back to "Choose…" with the real answer sitting
     * one line above in the DOM.
     *
     * Booleans arrive from the database as 0 and 1 as often as true and false,
     * and the string "0" is truthy in JavaScript, so a checkbox is read through
     * an explicit comparison rather than a cast.
     */
    if (current !== null && current !== undefined) {
      if (field.type === 'checkbox') {
        input.checked = (current === true || current === 1 || current === '1' || current === 'true');
      } else {
        input.value = String(current);
      }
    }

    wrap.appendChild(input);

    if (field.help) { wrap.appendChild(el('p', 'hint', field.help)); }

    /* THE SLOT applyFieldErrors() LOOKS FOR, named after the field the way the
       server names it in a 422 — `weight` → `weight-error`. */
    var error = el('p', 'field-error');
    error.id = field.name + '-error';
    error.hidden = true;
    wrap.appendChild(error);

    return wrap;
  }

  function inputType(type) {
    if (type === 'number' || type === 'decimal') { return 'number'; }
    if (type === 'date') { return 'date'; }
    if (type === 'datetime') { return 'datetime-local'; }
    if (type === 'tel') { return 'tel'; }
    if (type === 'email') { return 'email'; }
    if (type === 'password') { return 'password'; }
    return 'text';
  }

  function submitForm(event) {
    event.preventDefault();

    var form = $('form-form');
    var button = $('form-submit');
    var label = button.textContent;

    clearFieldErrors(form);
    show($('form-notice'), false);

    var values = {};
    form.querySelectorAll('[name]').forEach(function (input) {
      if (input.type === 'checkbox') { values[input.name] = input.checked; return; }

      var text = input.value.trim();

      /* AN EMPTY BOX IS LEFT OUT, NOT SENT AS "". On an update that is the
         difference between "I am not changing the phone number" and "the
         patient has no phone number", and the server reads it that way. */
      if (text !== '') { values[input.name] = text; }
    });

    button.disabled = true;
    button.textContent = 'Saving…';

    var body = { action: formState.key, values: values };
    if (formState.id) { body.id = formState.id; }

    api('POST', '/console/actions/' + encodeURIComponent(formState.key), body)
      .then(function (result) {
        closeDialog($('form-dialog'));
        toast('good', (result && result.message) || 'Done.');

        if (formState.after) { formState.after(); }
      })
      .catch(function (error) {
        var orphans = applyFieldErrors(error.fields);
        var first = firstInvalid(form);

        if (first) { first.focus(); }

        if (!first || orphans.length) {
          notice($('form-notice'), 'bad', orphans.length ? orphans.join(' ') : error.message, error.requestId);
          show($('form-notice'), true);
        }
      })
      .then(function () {
        button.disabled = false;
        button.textContent = label;
      });
  }

  /* ── Navigation ───────────────────────────────────────────────────────── */

  function goTo(view) {
    state.view = view;

    var tabs = $('tabs').querySelectorAll('.tab');
    for (var i = 0; i < tabs.length; i++) {
      var on = tabs[i].getAttribute('data-view') === view;
      if (on) { tabs[i].setAttribute('aria-current', 'page'); }
      else { tabs[i].removeAttribute('aria-current'); }
    }

    ['queues', 'register', 'find', 'node', 'screen', 'record'].forEach(function (name) {
      show($('view-' + name), name === view);
    });

    /* LEAVING THE TREE'S SCREENS CLEARS THE TREE'S MARK. Otherwise pressing
       Queues leaves "Blood units" still looking like the page you are on. */
    if (view !== 'screen' && view !== 'record') { markOpenScreen(''); }

    if (view === 'queues') { refreshQueues(); }
    if (view === 'node') { refreshNode(); }
    if (view === 'find') { $('term').focus(); renderRecent(); }
    if (view === 'register') { $('fullName').focus(); }
  }

  /* ── Queues ───────────────────────────────────────────────────────────── */

  function refreshQueues(background) {
    return api('GET', '/visits/queues', undefined, background).then(function (counts) {
      state.counts = counts || {};
      renderTiles();
      if (state.queue) { return renderQueue(state.queue); }
    }).catch(function (error) {
      toast('bad', error.message, error.requestId);
    });
  }

  function renderTiles() {
    var box = clear($('queue-tiles'));
    var counts = state.counts;

    /* THIS RUNS ON EVERY POLL. The outcome strip lives outside #queue-tiles so
       the grid can be the benches alone, which means clear() does not reach it
       — and without this, every refresh left another copy behind. */
    var stale = document.querySelector('.tiles-outcome');
    if (stale && stale.parentNode) { stale.parentNode.removeChild(stale); }

    var names = QUEUE_ORDER.slice();
    Object.keys(counts).forEach(function (key) {
      if (names.indexOf(key) < 0) { names.push(key); }
    });

    /*
     * CLOSED AND CANCELLED ARE NOT QUEUES. Nobody is waiting in them, nobody
     * works them, and nothing can leave them — VisitStatus.IsFinal is exactly
     * these two. Sitting in the same grid as the benches they read as two more
     * places a patient could be standing, and on a phone they pushed the one
     * patient who IS waiting further down. They stay reachable, under a rule.
     */
    var outcomes = names.filter(function (name) { return OUTCOME.indexOf(name) >= 0; });
    var benches = names.filter(function (name) { return OUTCOME.indexOf(name) < 0; });

    function tileFor(name, into) {
      var n = counts[name] || 0;

      var tile = el('button', 'tile' + (n === 0 ? ' is-idle' : ''));
      tile.type = 'button';
      tile.setAttribute('data-queue', name);
      tile.setAttribute('aria-pressed', state.queue === name ? 'true' : 'false');
      tile.appendChild(el('span', 'n', n));
      tile.appendChild(el('span', 'q', label(name)));

      tile.addEventListener('click', function () {
        /* A NEW QUEUE STARTS AT ONE PAGE. Carrying the previous queue's
           "show more" over would open a different queue already expanded. */
        if (state.queue !== name) { state.shown = PAGE; }

        state.queue = (state.queue === name) ? null : name;
        renderTiles();
        if (state.queue) { renderQueue(state.queue); }
        else { clear($('queue-list')); }
      });

      into.appendChild(tile);
    }

    benches.forEach(function (name) { tileFor(name, box); });

    if (outcomes.length) {
      var outcomeBox = el('div', 'tiles-outcome');
      outcomes.forEach(function (name) { tileFor(name, outcomeBox); });

      /* Outside .tiles, so the grid is the benches and nothing else. */
      box.parentNode.insertBefore(outcomeBox, box.nextSibling);
    }
  }

  /*
   * One queue, a page at a time.
   *
   * WHY A PAGE AND NOT ALL OF IT. This asked for limit=100 and drew whatever
   * came back, which is fine on a quiet morning and is a hundred rows of DOM on
   * a tablet during a vaccination drive — and the row somebody needs is at the
   * top either way, because the server sorts by urgency then by how long they
   * have waited.
   *
   * THE OFFSET IS SAFE HERE IN A WAY IT IS NOT ON A CURSORED LIST, and for a
   * stated reason: that sort only changes when somebody is triaged or sent on,
   * which is the change the reader wants to see anyway. A page boundary that
   * moves because a patient was called is not a bug on this screen.
   */
  function renderQueue(status) {
    var box = $('queue-list');
    var want = Math.max(PAGE, state.shown || PAGE);

    return api('GET', '/visits/queues/' + encodeURIComponent(status)
        + '?limit=' + (want + 1))
      .then(function (visits) {
        clear(box);

        var head = el('div', 'view-head');
        head.appendChild(el('h2', null, label(status)));
        box.appendChild(head);

        if (!visits || !visits.length) {
          state.shown = PAGE;
          box.appendChild(el('div', 'empty', 'Nobody is in ' + label(status).toLowerCase() + '.'));

          return;
        }

        /* ONE MORE WAS ASKED FOR THAN IS SHOWN, which is how "is there more"
           is answered without a second count query. The extra row is not
           drawn. */
        var more = visits.length > want;
        var page = more ? visits.slice(0, want) : visits;

        state.shown = page.length;

        var rows = el('div', 'rows');
        page.forEach(function (visit) { rows.appendChild(visitRow(visit)); });
        box.appendChild(rows);

        if (more) {
          var button = el('button', 'btn btn-quiet btn-block', 'Show ' + PAGE + ' more');
          button.type = 'button';
          button.addEventListener('click', function () {
            state.shown = page.length + PAGE;
            renderQueue(status);
          });
          box.appendChild(button);
        }
      })
      .catch(function (error) {
        clear(box).appendChild(el('div', 'empty', error.message));
      });
  }

  function visitRow(visit) {
    var row = el('div', 'row');

    var top = el('div', 'row-top');
    top.appendChild(el('span', 'row-name', visit.patientName || '(no name)'));
    if (visit.patientNo) { top.appendChild(el('span', 'row-no', visit.patientNo)); }

    /*
     * HOW LONG IN THIS QUEUE, NOT HOW LONG SINCE REGISTRATION.
     *
     * This used to read ago(visit.createdAt), which is the age of the VISIT —
     * so a patient who registered at eight, was seen, went to the lab and came
     * back at eleven showed "3 hours" on the doctor's queue, where they had
     * been waiting four minutes. Everyone on an afternoon queue looked
     * neglected, which is the same as nobody looking neglected.
     *
     * The server computes it from hms_visit_status_log — the row written when
     * the patient ENTERED this status — and falls back to the visit's own age
     * when there is no log row, which is what a visit created before this
     * existed looks like.
     */
    var waited = typeof visit.waitingMinutes === 'number' ? visit.waitingMinutes : null;
    var since = visit.enteredAt || visit.createdAt;

    var when = el(
      'span',
      'row-when' + (waited === null ? '' : waited >= WAIT_VERY_LONG
        ? ' is-very-long'
        : waited >= WAIT_LONG ? ' is-long' : ''),
      waited === null ? ago(since) : waiting(waited));

    when.title = visit.enteredAt
      ? 'In this queue since ' + exact(visit.enteredAt)
      : 'Visit opened ' + exact(visit.createdAt);

    top.appendChild(when);
    row.appendChild(top);

    var meta = el('div', 'row-meta');
    /* THE SERVER'S LABEL, not a lookup here: VisitType.Label owns the wording,
       and a walk-in is marked because it is the one type that may be in front
       of the person reading this row rather than booked. */
    meta.appendChild(el(
      'span',
      'chip' + (visit.type === 'walk_in' ? ' is-walkin' : ''),
      visit.typeLabel || visit.type || ''));
    if (visit.visitNo) {
      meta.appendChild(document.createTextNode(' '));
      meta.appendChild(el('span', 'row-no', visit.visitNo));
    }

    /*
     * WHO THIS IS, not just what they are called. The row carried the name and
     * the patient number; five of this branch's nine patients are called
     * "Grace Atim" and a number is not what anybody reads across a counter.
     * Sex and age are what clinical staff use to tell two people apart, the
     * Find list already showed both, and the queue row simply had not.
     */
    var identity = [];
    if (visit.patientSex) { identity.push(visit.patientSex); }

    var visitAge = ageText(visit);
    if (visitAge) { identity.push(visitAge); }

    if (identity.length) {
      /* The separator belongs INSIDE the span, so the visit number and the
         sex do not read as one token ("HK-V000005 female"). */
      meta.appendChild(document.createTextNode(' '));
      meta.appendChild(el('span', 'row-who', '\u00b7 ' + identity.join(' \u00b7 ')));
    }

    row.appendChild(meta);

    /* How urgent triage judged this patient. It lives on the VITALS, because
       that is where the finding was made — a visit has no urgency until
       somebody has looked at the patient. */
    var urgency = visit.vitals && visit.vitals.triageCategory;

    if (urgency) {
      meta.appendChild(document.createTextNode(' '));
      meta.appendChild(el('span', 'cat is-' + urgency, TriageLabel(urgency)));
    }

    if (visit.complaint) { row.appendChild(el('div', 'row-complaint', visit.complaint)); }

    /*
     * THE NUMBERS, NOT THE WORD "TRIAGED". Whoever reads this queue is
     * deciding who to call next, and a temperature of 38.9 decides that. The
     * out-of-range marks are the SERVER'S (`abnormal`), so the thresholds live
     * in one place and a hospital that retunes them re-colours this row.
     */
    if (visit.vitals) { row.appendChild(vitalsLine(visit.vitals)); }

    /*
     * THE BUTTONS ARE THE SERVER'S `nextStatuses`, not a state machine copied
     * into this file. VisitStatus owns which moves are legal; a second copy
     * here would drift and start offering moves the node then refuses.
     */
    /*
     * nextStatuses IS THE DOMAIN'S ANSWER, NOT THIS PERSON'S.
     * VisitStatus.NextFrom(status) takes no roles, so the server returns the
     * same list to everybody — while VisitService refuses the move itself with
     * permit.Require('visits', AccessLevel.Create) BEFORE it ever consults
     * MayMove. Drawn ungated, that handed owner, bloodbank and records a row of
     * buttons where every one answered 403, which is the exact thing
     * applyPermissions() exists to prevent.
     */
    var next = may('visits', 'create') ? (visit.nextStatuses || []) : [];

    /*
     * THE ACTION ROW IS NOT THE "SEND TO" GROUP, and conflating the two cost
     * somebody their Slip button: this whole block used to be inside
     * `if (next.length)`, so gating the moves on visits:create took Vitals,
     * Elsewhere…, Slip and Void vitals with it. A person who may not move a
     * visit may still print the slip for it, and a nurse who may not move it
     * may still record the observations. Each control carries its own gate.
     */
    var actions = el('div', 'row-actions');

    if (next.length) {
      actions.appendChild(el('span', 'lbl', 'Send to'));

      next.forEach(function (to) {
        /*
         * CANCELLING IS NOT A STEP ALONG THE PATH, though the domain models it
         * as one: `cancelled` is in Onward from EVERY status, so it arrives
         * here in the same list as "Lab done" and was drawn in the same
         * btn-small. VisitStatus has [Cancelled] = [] and IsFinal true — the
         * visit can never be reopened, and the patient has to be registered
         * again under a NEW visit number. It gets the destructive style; it
         * is already last in every Onward list, so no reordering is needed.
         */
        var destructive = to === 'cancelled';
        var button = el('button', 'btn btn-small' + (destructive ? ' btn-danger' : ''), label(to));
        button.type = 'button';

        if (destructive) {
          button.title = 'Cancel this visit. It cannot be reopened.';
        }

        button.addEventListener('click', function () {
          moveVisit(visit, to, row);
        });
        actions.appendChild(button);
      });
    }

    /*
     * VITALS FIRST, because on the triage queue it is the whole job: the
     * nurse takes the measurements and the save sends the patient on, so
     * the ordinary path is one button rather than two.
     */
    var vitals = el('button', 'btn btn-small', visit.vitals ? 'Vitals again' : 'Vitals');
    vitals.type = 'button';
    vitals.addEventListener('click', function () { askVitals(visit); });
    show(vitals, may('vitals', 'create'));

    /* BEFORE the "Send to" label, not after it. Sitting inside that group it
       read as "Send to: Vitals again", which is not what the button does. */
    actions.insertBefore(vitals, actions.firstChild);

    /*
     * THE MANUAL SEND — SRS 4.2, and behind one extra click on purpose.
     *
     * A receptionist or an administrator may send a patient to any queue at
     * any time, and that is a real need: the lab closed early, this patient
     * must see the doctor now. But it is the EXCEPTION, so it is not a row of
     * buttons sitting at the same weight as the ordinary step — the ordinary
     * step should stay the easiest thing to do. The node refuses it for
     * anybody else regardless of what this draws.
     */
    if (maySendAnywhere()) {
      var more = el('button', 'btn btn-small btn-quiet', 'Elsewhere…');
      more.type = 'button';
      more.title = 'Send this patient to a queue out of the usual order. It is recorded as a manual send.';
      more.addEventListener('click', function () {
        more.remove();

        QUEUE_ORDER.forEach(function (to) {
          if (to === visit.status || next.indexOf(to) >= 0) { return; }

          var button = el('button', 'btn btn-small btn-quiet', label(to));
          button.type = 'button';
          button.addEventListener('click', function () { moveVisit(visit, to, row); });
          actions.appendChild(button);
        });
      });
      actions.appendChild(more);
    }

    /*
     * THE SLIP. What the patient carries to the next bench, and the only
     * thing on this row that leaves the building — so it is printed from
     * here rather than from a separate screen nobody would open.
     */
    if (may('visits', 'view')) {
      var slip = el('button', 'btn btn-small btn-quiet', 'Slip');
      slip.type = 'button';
      slip.title = 'Print this visit slip. A second one is marked DUPLICATE.';
      slip.addEventListener('click', function () { printSlip(visit, slip); });
      actions.appendChild(slip);
    }

    /*
     * TAKING A READING BACK — 'vitals' at ALL, which the matrix grants only
     * to triage and the nurse. It does NOT move the patient back: by the time
     * somebody notices the numbers were entered on the wrong patient, that
     * patient has physically walked to the doctor's room and this screen is
     * not the authority on where they are. What it undoes is the chart.
     */
    if (visit.vitals && visit.vitals.id && may('vitals', 'all')) {
      var undo = el('button', 'btn btn-small btn-danger', 'Void vitals');
      undo.type = 'button';
      undo.title = 'Take this reading back. It stays on record as voided, with your reason.';
      undo.addEventListener('click', function () { voidVitals(visit, undo); });
      actions.appendChild(undo);
    }

    /*
     * AN EMPTY ACTION ROW IS NOT AN ACTION ROW. A view-only role on a queue
     * they cannot move gets no buttons at all, and an 'row-actions' div with
     * nothing in it still carries its top margin.
     */
    if (actions.firstChild) { row.appendChild(actions); }

    return row;
  }

  /*
   * Void a set of vitals, with a reason.
   *
   * prompt() AND NOT A FIFTH DIALOG. The reason is REQUIRED by the server (four
   * characters at least) and this is a rare, deliberate act by the person who
   * took the reading; a modal with one field would be more code than the thing
   * it collects. If this grows a second field it should become a dialog.
   */
  function voidVitals(visit, button) {
    var reason = window.prompt(
      'Why is this reading being taken back?\n\n'
      + 'It stays on record as voided, with your name and this reason.');

    if (reason === null) { return; }

    reason = trimmed(reason);

    if (reason.length < 4) {
      toast('warn', 'A reason of at least four characters is needed.');

      return;
    }

    busy(button, true);

    api('POST', '/vitals/' + encodeURIComponent(visit.vitals.id) + '/void', { reason: reason })
      .then(function () {
        toast('good', 'The reading was taken back. The patient has not been moved.');

        if (state.queue) { renderQueue(state.queue); }

        refreshQueues();
      })
      .catch(function (error) { toast('bad', error.message, error.requestId); })
      .then(function () { busy(button, false); });
  }

  /* How urgent triage judged this patient, in the cloud's words. */
  function TriageLabel(value) {
    return value === 'emergency' ? 'Emergency'
      : value === 'priority' ? 'Priority'
      : value === 'queue' ? 'Queue'
      : value;
  }

  /*
   * One line of numbers, with the out-of-range ones marked.
   *
   * BUILT WITH createElement, like everything else here — never innerHTML. A
   * patient's note is server data and a console that pasted it as markup would
   * be one note away from running whatever was typed into it.
   */
  function vitalsLine(vitals) {
    var line = el('div', 'vitals');
    var flagged = {};

    (vitals.abnormal || []).forEach(function (f) { flagged[f.field] = f.direction; });

    function add(column, caption, value, unit) {
      if (value === undefined || value === null) { return; }

      var item = el('span', flagged[column] ? 'out is-' + flagged[column] : null);
      item.appendChild(document.createTextNode(caption + ' '));
      item.appendChild(el('b', null, String(value) + (unit || '')));

      /* The direction is in the mark's ::after as a glyph; a screen reader
         gets it in words instead of "temp 38.9" with nothing else. */
      if (flagged[column]) {
        item.title = caption + ' is ' + flagged[column] + ' for this hospital\'s range';
      }

      line.appendChild(item);
    }

    add('temperature', 'Temp', vitals.temperature, '°');
    add('pulse', 'Pulse', vitals.pulse);

    if (vitals.bpSystolic !== undefined && vitals.bpSystolic !== null) {
      /* ONE ITEM, NOT TWO. A blood pressure is read as 128/84, and splitting
         it would also double-mark a reading only one half of which is high. */
      var bp = el('span',
        (flagged.bp_systolic || flagged.bp_diastolic) ? 'out is-' + (flagged.bp_systolic || flagged.bp_diastolic) : null);
      bp.appendChild(document.createTextNode('BP '));
      bp.appendChild(el('b', null, vitals.bpSystolic + '/' + vitals.bpDiastolic));
      line.appendChild(bp);
    }

    add('spo2', 'SpO₂', vitals.spo2, '%');
    add('resp_rate', 'Resp', vitals.respRate);
    add('blood_sugar', 'Sugar', vitals.bloodSugar);
    add(null, 'BMI', vitals.bmi);
    add(null, 'MUAC', vitals.muac, 'cm');

    /* "taken ...", not a bare time. The row already carries one relative time
       — when the VISIT opened — and two unlabelled "just now" on one line do
       not say which is which. */
    line.appendChild(el('span', 'row-when', 'taken ' + since(vitals.recordedAt)));

    return line;
  }

  function moveVisit(visit, to, row) {
    /*
     * THE ONLY IRREVERSIBLE THING ON THIS SCREEN, AND IT WAS THE ONLY ONE THAT
     * DID NOT ASK. Removing a printer, abandoning a print job and signing a
     * colleague out all call window.confirm; cancelling a visit — which cannot
     * be undone by anybody, here or in the cloud — fired on a single tap, from
     * a 36px button sitting beside the ordinary next step.
     *
     * The patient is NAMED in the question, because a row is one of several on
     * screen and "are you sure?" does not tell you which one you hit.
     */
    if (to === 'cancelled') {
      var who = visit.patientName || 'this patient';
      var no = visit.visitNo ? ' (' + visit.visitNo + ')' : '';

      if (!window.confirm(
            'Cancel ' + who + '\u2019s visit' + no + '?\n\n'
            + 'A cancelled visit cannot be reopened. If they are seen today they '
            + 'will need a new visit, with a new number.')) {
        return;
      }
    }

    var buttons = row.querySelectorAll('button');
    for (var i = 0; i < buttons.length; i++) { buttons[i].disabled = true; }
    row.classList.add('is-busy');

    api('POST', '/visits/' + encodeURIComponent(visit.id) + '/status', { to: to })
      .then(function () {
        toast('good', (visit.patientName || 'The patient') + ' — '
          + (MOVED[to] || ('now ' + label(to).toLowerCase())) + '.');
        return refreshQueues();
      })
      .catch(function (error) {
        row.classList.remove('is-busy');
        for (var j = 0; j < buttons.length; j++) { buttons[j].disabled = false; }
        toast('bad', error.message, error.requestId);
      });
  }

  /*
   * A QUEUE LEFT OPEN GOES STALE, and a stale queue on a triage screen is a
   * person being skipped. Polling is cheap here — it is a local SQLite read
   * over loopback — but it stops while the tab is hidden, so a console left
   * open overnight is not asking all night.
   */
  function startPolling() {
    stopPolling();
    state.poll = setInterval(function () {
      if (document.hidden || !state.token) { return; }
      /* EVERY CALL ON THIS TIMER IS BACKGROUND. Nobody asked for any of them. */
      /* ON EVERY VIEW, because an alert is addressed to a PERSON and not to
         a screen: a nurse writing up a consultation is exactly who the ward
         needs to reach, and she is not looking at the queues. */
      refreshAlerts(true);

      if (state.view === 'queues') { refreshQueues(true); refreshChip(true); }
      else if (state.view === 'node') { refreshNode(true); }
      else { refreshChip(true); }
    }, 20000);
  }

  /* Minutes from now until a server timestamp, floored at zero. */
  function minutesUntil(stamp) {
    var at = parseUtc(stamp);

    if (!at) { return 0; }

    return Math.max(0, Math.round((at.getTime() - Date.now()) / 60000));
  }

  /* ── Idling ───────────────────────────────────────────────────────────────
   *
   * THE SESSION ENDS ON THE SERVER WHATEVER THIS DOES. SessionRepository holds
   * the expiry and FindAsync refuses a stale one; nothing here can extend that
   * by itself. What this adds is that the end does not arrive silently in the
   * middle of typing an address — the warning comes first, and "Stay signed
   * in" makes one real request, which is what touches the session.
   */
  function startIdleWatch() {
    ['pointerdown', 'keydown', 'wheel', 'touchstart'].forEach(function (name) {
      document.addEventListener(name, noteActivity, { passive: true });
    });

    noteActivity();

    if (state.idle.timer) { clearInterval(state.idle.timer); }

    state.idle.timer = setInterval(checkIdle, 20000);
  }

  function stopIdleWatch() {
    if (state.idle.timer) { clearInterval(state.idle.timer); }
    state.idle.timer = 0;
  }

  function noteActivity() {
    state.idle.at = Date.now();

    if (state.idle.warned) {
      state.idle.warned = false;

      var dialog = $('idle-dialog');
      if (dialog.open) { dialog.close(); }
    }
  }

  function checkIdle() {
    if (!state.user || state.idle.warned) { return; }

    var minutes = (Date.now() - state.idle.at) / 60000;
    var limit = (state.idle.minutes || 15) * IDLE_WARN_AT;

    if (minutes < limit) { return; }

    state.idle.warned = true;

    var left = Math.max(1, Math.round((state.idle.minutes || 15) - minutes));

    $('idle-sub').textContent = 'This console has been idle. You will be signed out in about '
      + left + ' minute' + (left === 1 ? '' : 's') + ' unless you carry on.';

    var dialog = $('idle-dialog');
    if (!dialog.open) { dialog.showModal(); }
  }

  /*
   * One real request, because that is what touches the session.
   *
   * A CLIENT-SIDE TIMER RESET WOULD BE A LIE: the server's expiry is only
   * extended by a request reaching AccessService.AuthenticateAsync, so a
   * button that only cleared a local flag would leave somebody confidently
   * signed in and then thrown out mid-save.
   */
  function staySignedIn() {
    var dialog = $('idle-dialog');

    api('GET', '/auth/me')
      .then(function (user) {
        noteActivity();
        if (dialog.open) { dialog.close(); }
        state.permissions = (user && user.permissions) || state.permissions;
      })
      .catch(function () {
        if (dialog.open) { dialog.close(); }
        signedOut('Your session had already ended. Sign in again.');
      });
  }

  function stopPolling() {
    if (state.poll) { clearInterval(state.poll); state.poll = 0; }
  }

  /* ── Registering a patient ────────────────────────────────────────────── */

  function ageMode(mode) {
    var segments = document.querySelectorAll('[data-age]');
    for (var i = 0; i < segments.length; i++) {
      segments[i].classList.toggle('is-on', segments[i].getAttribute('data-age') === mode);
    }
    show($('age-years-wrap'), mode === 'years');
    show($('age-dob-wrap'), mode === 'dob');

    /* Only the active one is ever sent — see `trimmed` below. */
    if (mode === 'years') { $('dob').value = ''; } else { $('ageYears').value = ''; }
  }

  /*
   * EMPTY IS OMITTED, NOT SENT AS "". The server's optional strings are checked
   * with `is { Length: > 0 }`, so "" and absent behave the same for most of
   * them — but `Dob` is also checked with `is null`, and an empty string is not
   * null. Sending "" there would satisfy "a date of birth or an age was given"
   * while supplying neither.
   */
  function trimmed(value) {
    if (value === undefined || value === null) { return undefined; }
    var text = String(value).trim();
    return text.length ? text : undefined;
  }

  function register(event) {
    event.preventDefault();

    var form = $('register-form');
    var button = $('register-button');
    var box = $('register-notice');

    clearFieldErrors(form);
    show(box, false);

    var years = trimmed($('ageYears').value);

    var body = {
      fullName: trimmed($('fullName').value),
      sex: trimmed($('sex').value),
      dob: trimmed($('dob').value),
      ageYears: years === undefined ? undefined : Number(years),
      phone: trimmed($('phone').value),
      address: trimmed($('address').value),
      nationalId: trimmed($('nationalId').value),
      nextOfKinName: trimmed($('nextOfKinName').value),
      nextOfKinPhone: trimmed($('nextOfKinPhone').value),
      notes: trimmed($('notes').value)
    };

    button.disabled = true;
    button.textContent = 'Registering…';

    api('POST', '/patients', body).then(function (patient) {
      form.reset();
      ageMode('years');
      rememberPatient(patient);
      showNewPatient(patient);
      toast('good', 'Registered ' + (patient.fullName || 'the patient')
        + ' as ' + (patient.patientNo || 'a new patient') + '.');
    }).catch(function (error) {
      if (error.status === 422 && error.fields) {
        var orphans = applyFieldErrors(error.fields);
        if (orphans.length) { notice(box, 'bad', orphans.join(' ')); }
        var invalid = firstInvalid(form);
        if (invalid) { invalid.focus(); }
      } else {
        notice(box, 'bad', error.message, error.requestId);
      }
    }).then(function () {
      button.disabled = false;
      button.textContent = 'Register patient';
    });
  }

  /*
   * The patient number is the thing that gets written on paper and called out,
   * so it is the biggest item on the card — and the next step in a real
   * reception desk's flow is immediately opening a visit.
   */
  function showNewPatient(patient) {
    var box = clear($('register-result'));
    var card = el('div', 'card');

    card.appendChild(el('h3', null, patient.fullName || '(no name)'));

    var facts = el('dl', 'facts');
    facts.appendChild(fact('Patient number', patient.patientNo || '—'));
    if (patient.sex) { facts.appendChild(fact('Sex', patient.sex)); }
    if (patient.ageYears !== undefined && patient.ageYears !== null) {
      facts.appendChild(fact('Age', patient.ageYears + ' years'));
    }
    if (patient.dob) { facts.appendChild(fact('Date of birth', patient.dob)); }
    if (patient.phone) { facts.appendChild(fact('Phone', patient.phone)); }
    card.appendChild(facts);

    var actions = el('div', 'row-actions');
    var open = el('button', 'btn btn-primary', 'Open a visit');
    open.type = 'button';
    open.addEventListener('click', function () { askVisit(patient); });
    actions.appendChild(open);
    card.appendChild(actions);

    box.appendChild(card);
  }

  function fact(name, value) {
    var row = el('div', 'fact');
    row.appendChild(el('dt', null, name));
    row.appendChild(el('dd', null, value));
    return row;
  }

  /* ── Finding a patient ────────────────────────────────────────────────── */

  function find(event) {
    event.preventDefault();

    var term = $('term').value.trim();

    if (!term) { $('term').focus(); return; }

    // A NEW SEARCH STARTS AT ONE PAGE. Keeping the previous depth would make
    // the second search quietly ask for 75 rows because the first one was
    // paged through.
    state.found = PAGE;

    return runFind(term);
  }

  /*
   * One page of search results, with a "show more" when there is more.
   *
   * THE SAME "ASK FOR ONE EXTRA" AS THE QUEUE. A fixed limit of 25 was the
   * previous behaviour and it was indistinguishable from a complete answer:
   * a common surname in a hospital with 40 000 patients returned 25 rows and
   * no indication whatever that the 26th existed, so staff registered a second
   * record for a patient who was already there — which is the precise failure
   * the search exists to prevent.
   */
  function runFind(term) {
    show($('find-recent'), false);

    var box = clear($('find-results'));
    var want = Math.max(PAGE, state.found || PAGE);

    box.appendChild(el('div', 'empty', 'Searching\u2026'));

    return api('GET', '/patients?term=' + encodeURIComponent(term)
        + '&limit=' + (want + 1))
      .then(function (patients) {
        clear(box);

        if (!patients || !patients.length) {
          state.found = PAGE;

          box.appendChild(el('div', 'empty',
            'No patient matches \u201c' + term + '\u201d on this node. '
            + 'If they were registered at another branch today, this node may not have it yet.'));
          return;
        }

        var more = patients.length > want;
        var page = more ? patients.slice(0, want) : patients;
        var capped = page.length >= FIND_CEILING;

        state.found = page.length;

        var rows = el('div', 'rows');
        page.forEach(function (patient) { rows.appendChild(patientRow(patient)); });
        box.appendChild(rows);

        if (capped) {
          box.appendChild(el('div', 'row-when',
            'This is as many as the node will return at once. There may be more \u2014 '
            + 'search by card number, phone or national ID to narrow it.'));
        } else if (more) {
          /*
           * AND IT SAYS SO IN WORDS. "Show 25 more" alone reads as a
           * convenience; the sentence above it is the one that stops somebody
           * registering a duplicate because they scrolled to the bottom of a
           * page and concluded the patient was not there.
           */
          box.appendChild(el('div', 'row-when',
            'There are more matches than are shown. Narrow the search, or show more '
            + 'before deciding this patient is not on record.'));

          var button = el('button', 'btn btn-quiet btn-block', 'Show ' + PAGE + ' more');
          button.type = 'button';
          button.addEventListener('click', function () {
            state.found = page.length + PAGE;
            runFind(term);
          });
          box.appendChild(button);
        }
      })
      .catch(function (error) {
        clear(box).appendChild(el('div', 'empty', error.message));
      });
  }

  /* ── Registering somebody who is already on file ───────────────────────
   *
   * THE COMMONEST WAY A HOSPITAL RECORD SET ROTS, and this branch is already
   * living it: of nine patients, five are "Grace Atim" and three are "Amina
   * Nakato" — identical on name, sex, age AND phone, because nothing ever
   * asked. Once they exist nothing can tell them apart, so the only moment
   * worth spending is BEFORE the second one is written.
   *
   * IT NEVER BLOCKS. Two people really are called Grace Atim, and a console
   * that refuses the second one teaches staff to type "Grace Atim 2". What it
   * does is show who is already there and offer to open a visit on them
   * instead, which is what the clerk wanted in nearly every real case.
   */
  var DUPE_WAIT = 400;

  function watchForDuplicates() {
    var input = $('fullName');
    var box = $('dupe-warning');
    if (!input || !box) { return; }

    var timer = null;
    var lastAsked = '';

    function hide() { clear(box); show(box, false); }

    input.addEventListener('input', function () {
      if (timer) { window.clearTimeout(timer); }

      var term = input.value.trim();

      /* Two characters match half the register; the lookup is not useful until
         there is a name to match. */
      if (term.length < 3) { lastAsked = ''; hide(); return; }

      timer = window.setTimeout(function () {
        if (term === lastAsked) { return; }
        lastAsked = term;

        api('GET', '/patients?term=' + encodeURIComponent(term) + '&limit=6')
          .then(function (patients) {
            /* The clerk kept typing while this was in flight; that answer is
               about a name they have already moved on from. */
            if (input.value.trim() !== term) { return; }
            if (!patients || !patients.length) { hide(); return; }

            drawDuplicates(box, patients);
          })
          .catch(function () {
            /* A failed lookup must never stand between a patient and being
               registered. Silent: the form still works. */
            hide();
          });
      }, DUPE_WAIT);
    });

    /* Cleared form, cleared warning. */
    var form = $('register-form');
    if (form) { form.addEventListener('reset', function () { lastAsked = ''; hide(); }); }
  }

  function drawDuplicates(box, patients) {
    clear(box);

    var n = patients.length;
    box.appendChild(el('div', 'dupes-head',
      n === 1
        ? 'One patient is already registered under this name.'
        : n + ' patients are already registered under this name.'));

    var list = el('div', 'dupes-list');

    patients.slice(0, 5).forEach(function (patient) {
      var item = el('div', 'dupes-item');
      item.appendChild(el('span', 'row-name', patient.fullName || '(no name)'));
      if (patient.patientNo) { item.appendChild(el('span', 'row-no', patient.patientNo)); }

      var bits = [];
      if (patient.sex) { bits.push(patient.sex); }
      var age = ageText(patient);
      if (age) { bits.push(age); }
      if (patient.phone) { bits.push(patient.phone); }
      if (bits.length) { item.appendChild(el('span', '', bits.join(' \u00b7 '))); }

      /* THE WAY OUT OF THE DUPLICATE, offered where the mistake happens.
         Only to somebody who may open a visit; everyone else still sees who
         is on file, which is the part that prevents the second record. */
      if (may('visits', 'create')) {
        var open = el('button', 'btn btn-small', 'Open a visit');
        open.type = 'button';
        open.addEventListener('click', function () { askVisit(patient); });
        item.appendChild(open);
      }

      list.appendChild(item);
    });

    box.appendChild(list);

    box.appendChild(el('div', 'row-when',
      'If this is somebody new who happens to share the name, carry on \u2014 '
      + 'registering is not blocked.'));

    show(box, true);
  }

  function patientRow(patient) {
    var row = el('div', 'row');

    var top = el('div', 'row-top');
    top.appendChild(el('span', 'row-name', patient.fullName || '(no name)'));
    if (patient.patientNo) { top.appendChild(el('span', 'row-no', patient.patientNo)); }
    row.appendChild(top);

    var bits = [];
    if (patient.sex) { bits.push(patient.sex); }

    var age = ageText(patient);
    if (age) { bits.push(age); }

    if (patient.phone) { bits.push(patient.phone); }
    if (bits.length) { row.appendChild(el('div', 'row-meta', bits.join(' · '))); }

    var actions = el('div', 'row-actions');

    /* OFFERED ONLY TO THE ROLES THAT HAVE IT. The node refuses the action
       either way; this is about not showing a button that answers 403. */
    if (may('visits', 'create')) {
      var open = el('button', 'btn btn-small', 'Open a visit');
      open.type = 'button';
      open.addEventListener('click', function () { askVisit(patient); });
      actions.appendChild(open);
    }

    if (may('patients', 'view')) {
      var card = el('button', 'btn btn-small btn-quiet', 'Card');
      card.type = 'button';
      card.title = 'Print this patient\'s card. Every print is recorded; a second one is marked DUPLICATE.';
      card.addEventListener('click', function () { printCard(patient, card); });
      actions.appendChild(card);
    }

    /*
     * CORRECTING DETAILS IS 'all', NOT 'create' \u2014 the matrix's own
     * distinction, and the right one: a nurse who may register a walk-in may
     * not rewrite an existing record's name.
     */
    if (may('patients', 'all')) {
      var edit = el('button', 'btn btn-small btn-quiet', 'Correct');
      edit.type = 'button';
      edit.addEventListener('click', function () { askEdit(patient); });
      actions.appendChild(edit);
    }

    if (actions.firstChild) { row.appendChild(actions); }

    return row;
  }

  /* ── Correcting a patient ─────────────────────────────────────────────────
   *
   * THE FORM IS SENT AS A SPARSE OBJECT, and that is the whole subtlety here.
   * UpdatePatientRequest reads an ABSENT key as "leave it alone" and an EMPTY
   * STRING as "clear it", so a form that posted every box would blank every
   * field the person did not happen to retype. Only boxes whose value DIFFERS
   * from what was loaded are sent.
   */
  var EDIT_FIELDS = [
    'fullName', 'sex', 'ageYears', 'phone', 'address',
    'nationalId', 'nextOfKinName', 'nextOfKinPhone', 'notes'
  ];

  function askEdit(patient) {
    state.editing = patient;

    $('edit-for').textContent = (patient.fullName || '(no name)')
      + (patient.patientNo ? ' \u2014 ' + patient.patientNo : '');

    EDIT_FIELDS.forEach(function (name) {
      var box = $('e-' + name);
      var value = patient[name];

      box.value = (value === null || value === undefined) ? '' : String(value);
    });

    $('e-reason').value = '';

    clearFieldErrors($('edit-form'));
    show($('edit-notice'), false);

    openDialog($('edit-dialog'));
    setTimeout(function () { $('e-fullName').focus(); }, 0);
  }

  function saveEdit() {
    var patient = state.editing;

    if (!patient) { return; }

    var body = { id: patient.id };
    var touched = 0;
    var emptyAge = false;

    EDIT_FIELDS.forEach(function (name) {
      var typed = trimmed($('e-' + name).value);
      var was = patient[name];

      var before = (was === null || was === undefined) ? '' : String(was);

      if (typed === before) { return; }

      touched += 1;

      /*
       * AN EMPTY BOX THAT WAS NOT EMPTY MEANS CLEAR IT, and it is sent as ''
       * rather than omitted — that is the three-state convention the server
       * documents in UpdatePatientRequest.
       */
      if (name === 'ageYears') {
        /*
         * AND AN AGE CANNOT BE CLEARED, which is a real limit of the server
         * rather than something to paper over here. UpdatePatientRequest reads
         * `age_years` with `if (AgeYears is not null)`, and in System.Text.Json
         * an absent integer and an explicit null arrive identically — so there
         * is no value this client could send that would mean "remove it".
         * Sending null anyway would be a save that reports success and changes
         * nothing, which is the failure nobody notices. Said out loud instead.
         */
        if (typed === '') {
          emptyAge = true;
          touched -= 1;

          return;
        }

        body[name] = Number(typed);

        return;
      }

      body[name] = typed;
    });

    if (emptyAge) {
      applyFieldErrors({
        'e-ageYears': 'An age cannot be removed here. Set a date of birth instead, '
          + 'or put the right age in.'
      });

      if (!touched) { return; }
    }

    if (!touched) {
      closeDialog($('edit-dialog'));
      toast('warn', 'Nothing was changed.');

      return;
    }

    var reason = trimmed($('e-reason').value);
    if (reason) { body.reason = reason; }

    var button = $('edit-save');
    busy(button, true);
    clearFieldErrors($('edit-form'));

    api('PUT', '/patients/' + encodeURIComponent(patient.id), body)
      .then(function (updated) {
        closeDialog($('edit-dialog'));
        state.editing = null;
        toast('good', (updated.fullName || 'The record') + ' was corrected.');

        if (state.view === 'find') { $('find-form').dispatchEvent(new Event('submit')); }
      })
      .catch(function (error) {
        if (error.fields) { applyFieldErrors(prefixed(error.fields)); }

        notice($('edit-notice'), 'bad', error.message, error.requestId);
      })
      .then(function () { busy(button, false); });
  }

  /*
   * The server names its fields as the DTO does \u2014 `fullName` \u2014 and this
   * dialogue's inputs are `e-fullName`, because the register form already owns
   * the unprefixed ids on the same page. Two elements with one id is the bug
   * where a field error lands on the wrong form.
   */
  function prefixed(fields) {
    var out = {};

    Object.keys(fields || {}).forEach(function (key) { out['e-' + key] = fields[key]; });

    return out;
  }

  /* ── Opening a visit ──────────────────────────────────────────────────── */

  function askVisit(patient) {
    state.patient = patient;
    rememberPatient(patient);

    $('visit-for').textContent = (patient.fullName || 'This patient')
      + (patient.patientNo ? ' · ' + patient.patientNo : '');
    $('visitType').value = 'opd';
    $('skipTriage').checked = false;
    $('complaint').value = '';
    clearFieldErrors($('visit-form'));
    show($('visit-notice'), false);
    routeHint();

    var dialog = $('visit-dialog');
    if (typeof dialog.showModal === 'function') { dialog.showModal(); }
    else { dialog.setAttribute('open', 'open'); }
  }

  /*
   * A PREDICTION, AND ONLY A HINT. VisitType.FirstQueue decides, and only a
   * walk-in that was explicitly marked may skip triage. The confirmation after
   * the visit is created uses the status the SERVER returned, so if this rule
   * ever changes the hint is merely out of date rather than wrong about what
   * happened.
   */
  function routeHint() {
    var walkIn = $('visitType').value === 'walk_in';
    var skipping = walkIn && $('skipTriage').checked;

    /* The checkbox only exists for the type that may use it. */
    show($('skip-triage-row'), walkIn);
    if (!walkIn) { $('skipTriage').checked = false; }

    $('visit-route-hint').textContent = skipping
      ? 'This visit goes straight to the doctor, skipping triage.'
      : 'This visit will join the triage queue.';
  }

  function openVisit() {
    var patient = state.patient;
    if (!patient) { return; }

    var form = $('visit-form');
    var button = $('visit-open');
    var box = $('visit-notice');

    clearFieldErrors(form);
    show(box, false);

    button.disabled = true;
    button.textContent = 'Opening…';

    api('POST', '/visits', {
      patientId: patient.id,
      type: $('visitType').value,
      skipTriage: $('skipTriage').checked,
      complaint: trimmed($('complaint').value)
    }).then(function (visit) {
      closeVisitDialog();

      /* The "just registered" card offered this visit; leaving it on the
         Register tab invites a second visit for a patient who now has one. */
      clear($('register-result'));

      toast('good', 'Visit ' + (visit.visitNo || '') + ' opened for '
        + (patient.fullName || 'the patient') + ' — '
        + (MOVED[visit.status] || ('now ' + label(visit.status).toLowerCase())) + '.');

      /* Straight to the queue it landed in: that is where the next person
         handling this patient is looking. */
      state.queue = visit.status;
      goTo('queues');
    }).catch(function (error) {
      if (error.status === 422 && error.fields) {
        var orphans = applyFieldErrors(error.fields);
        if (orphans.length) { notice(box, 'bad', orphans.join(' ')); }
      } else {
        notice(box, 'bad', error.message, error.requestId);
      }
    }).then(function () {
      button.disabled = false;
      button.textContent = 'Open visit';
    });
  }

  function closeVisitDialog() {
    var dialog = $('visit-dialog');
    if (typeof dialog.close === 'function' && dialog.open) { dialog.close(); }
    else { dialog.removeAttribute('open'); }
  }

  /* ── Triage ───────────────────────────────────────────────────────────── */

  /*
   * The measurements, in the order the dialog asks for them, with the id of
   * the box and whether the server wants a whole number.
   *
   * ONE LIST, USED THREE WAYS: to clear the form, to build the request, and to
   * route a field error back to its box. Three hand-written lists would drift,
   * and the way they drift is a box that is never cleared — so the next
   * patient is recorded with the last one's weight.
   */
  var MEASUREMENTS = [
    { key: 'weight', id: 'v-weight' },
    { key: 'height', id: 'v-height' },
    { key: 'temperature', id: 'v-temperature' },
    { key: 'pulse', id: 'v-pulse', whole: true },
    { key: 'bpSystolic', id: 'v-bpSystolic', whole: true },
    { key: 'bpDiastolic', id: 'v-bpDiastolic', whole: true },
    { key: 'spo2', id: 'v-spo2', whole: true },
    { key: 'respRate', id: 'v-respRate', whole: true },
    { key: 'bloodSugar', id: 'v-bloodSugar' },
    { key: 'muac', id: 'v-muac' }
  ];

  /* The short name for each, as a queue row shows it. */
  var VITAL_SHORT = {
    temperature: 'Temp',
    bp_systolic: 'BP',
    bp_diastolic: 'BP',
    pulse: 'Pulse',
    resp_rate: 'Resp',
    spo2: 'SpO₂',
    blood_sugar: 'Sugar'
  };

  function askVitals(visit) {
    state.visit = visit;

    $('vitals-for').textContent = (visit.patientName || 'This patient')
      + (visit.visitNo ? ' · ' + visit.visitNo : '');

    MEASUREMENTS.forEach(function (m) { $(m.id).value = ''; });
    ['v-triageCategory', 'v-oedema', 'v-nutritionStatus'].forEach(function (id) { $(id).value = ''; });
    $('v-hasFever').checked = false;
    $('v-pvBleeding').checked = false;
    $('v-notes').value = '';
    show($('v-bmi'), false);

    clearFieldErrors($('vitals-form'));
    show($('vitals-notice'), false);

    /*
     * SAY WHAT SAVING WILL DO, before it does it. Recording vitals MOVES a
     * visit out of the triage queue (TriageService: only from waiting_triage),
     * and a nurse who does not expect that goes looking for a patient who has
     * already gone to the doctor's list.
     */
    $('v-route-hint').textContent = visit.status === 'waiting_triage'
      ? 'Saving these also sends this patient on to the doctor.'
      : 'This patient stays in ' + label(visit.status).toLowerCase() + '.';

    var dialog = $('vitals-dialog');
    if (typeof dialog.showModal === 'function') { dialog.showModal(); }
    else { dialog.setAttribute('open', 'open'); }

    $('v-weight').focus();
  }

  /*
   * The BMI preview.
   *
   * A PREVIEW AND NOTHING ELSE: it is never sent, and what the row ends up
   * showing is the server's stored value. The two use the same formula, so
   * they agree — but if they ever stopped agreeing, the stored one is the one
   * that is right and this is merely stale.
   */
  function previewBmi() {
    var kg = parseFloat($('v-weight').value);
    var cm = parseFloat($('v-height').value);
    var box = $('v-bmi');

    if (!(kg > 0) || !(cm > 0)) { show(box, false); return; }

    var metres = cm / 100;
    box.textContent = 'BMI ' + (Math.round((kg / (metres * metres)) * 10) / 10).toFixed(1)
      + ' — the saved value is calculated by this node.';
    show(box, true);
  }

  function saveVitals() {
    var visit = state.visit;
    if (!visit) { return; }

    var form = $('vitals-form');
    var button = $('vitals-save');
    var box = $('vitals-notice');

    clearFieldErrors(form);
    show(box, false);

    var body = {};

    MEASUREMENTS.forEach(function (m) {
      var text = trimmed($(m.id).value);
      if (text === undefined) { return; }

      var value = m.whole ? parseInt(text, 10) : parseFloat(text);

      /* NaN is not a measurement. An unparseable box is left out entirely so
         the server sees "not taken" rather than a null it has to interpret. */
      if (!isNaN(value)) { body[m.key] = value; }
    });

    var category = trimmed($('v-triageCategory').value);
    var oedema = trimmed($('v-oedema').value);
    var nutrition = trimmed($('v-nutritionStatus').value);
    var notes = trimmed($('v-notes').value);

    if (category) { body.triageCategory = category; }
    if (oedema) { body.oedema = oedema; }
    if (nutrition) { body.nutritionStatus = nutrition; }
    if (notes) { body.notes = notes; }

    /* AN UNTICKED BOX IS "NOT ASKED", NOT "NO". The column is nullable for
       that reason, and sending false would record a negative finding nobody
       made. Only a tick is sent. */
    if ($('v-hasFever').checked) { body.hasFever = true; }
    if ($('v-pvBleeding').checked) { body.pvBleeding = true; }

    button.disabled = true;
    button.textContent = 'Saving…';

    api('POST', '/visits/' + encodeURIComponent(visit.id) + '/vitals', body)
      .then(function (result) {
        closeVitalsDialog();

        var flags = (result.vitals && result.vitals.abnormal) || [];
        var who = visit.patientName || 'The patient';

        if (result.movedOn) {
          toast('good', who + ' — triaged, and now ' + (MOVED[result.visit.status] || 'sent on') + '.');
        } else {
          toast('good', who + ' — vitals recorded.');
        }

        /* A SECOND, SEPARATE WARNING for anything out of range. It is not an
           error and the save succeeded, so it must not look like a failure —
           but it is the reason a nurse would call this patient sooner. */
        if (flags.length) {
          toast('warn', who + ' — ' + flags.map(function (f) {
            return (VITAL_SHORT[f.field] || f.field) + ' ' + f.value + ' is '
              + f.direction + ' (expected ' + f.low + '–' + f.high + ')';
          }).join('; ') + '.');
        }

        if (result.movedOn) { state.queue = result.visit.status; }

        return refreshQueues();
      })
      .catch(function (error) {
        if (error.status === 422 && error.fields) {
          var orphans = applyFieldErrors(error.fields);
          if (orphans.length) { notice(box, 'bad', orphans.join(' ')); }
        } else {
          notice(box, 'bad', error.message, error.requestId);
        }
      })
      .then(function () {
        button.disabled = false;
        button.textContent = 'Save vitals';
      });
  }

  function closeVitalsDialog() {
    var dialog = $('vitals-dialog');
    if (typeof dialog.close === 'function' && dialog.open) { dialog.close(); }
    else { dialog.removeAttribute('open'); }
  }

  /* ── Printing ─────────────────────────────────────────────────────────────
   *
   * THE NODE PRINTS THE PAPER NOW, NOT THIS FILE. These functions used to lay a
   * card out in HTML and hand it to window.print(); the node sends ESC/POS
   * straight at the printer instead, so there is no dialog, no per-workstation
   * driver, and the paper is identical on every desk. What comes back is what
   * the paper SAYS, line by line, already laid out for that printer's width.
   *
   * SO THE PREVIEW IS A <pre>, NOT MARKUP. The lines are text and are placed
   * with textContent — a patient's name containing a bracket is a name, not a
   * script-injection question, on the one screen that is printed and filed.
   *
   * THE SERVER STILL DECIDES WHETHER THIS IS A DUPLICATE. Each print is a POST
   * that writes hms_print_log and answers with the copy number, so reloading
   * the page cannot turn a reprint back into an original — PRN-4.
   */

  function printCard(patient, button) {
    issue('/patients/' + encodeURIComponent(patient.id) + '/card', button, 'patient card');
  }

  function printSlip(visit, button) {
    issue('/visits/' + encodeURIComponent(visit.id) + '/slip', button, 'visit slip');
  }

  /*
   * ── THE FOUR A TILL HANDS OVER ───────────────────────────────────────────
   *
   * Item 1 of the 20 December change requests: "No Print button is visible on
   * bills, receipts or invoices. Add one on the bill screen for receipt,
   * invoice, prescription and shift summary."
   *
   * A TABLE KEYED BY SCREEN, so the button appears in BOTH places a cashier
   * looks — on the row in the list, and at the top of the record once it is
   * open. The list is where the request puts it; the record is where somebody
   * who has just read a bill is already standing.
   *
   * EACH DOCUMENT IS KEYED ON ITS OWN RECORD. A receipt belongs to a PAYMENT,
   * not to the bill: a part-paid bill has several, each with its own copy
   * count, and keying them all on the bill would stamp the second payment's
   * receipt DUPLICATE. That is why `receipt` here is the payments screen and
   * `bills` is the invoice.
   *
   * NO GATE IS WRITTEN HERE, AND THAT IS NOT AN OVERSIGHT. Each of these four
   * prints on exactly the permission that opens the screen it sits on —
   * billing:view for a bill, pos:view for a prescription, reports:view for a
   * shift — so a person looking at the list already holds it. The server
   * checks regardless; this table only decides where a button is drawn.
   */
  var PRINTABLE = {
    bills: {
      what: 'invoice',
      label: 'Invoice',
      said: 'Print an invoice for this bill. It says what is owed and is not a receipt.',
      path: function (id) { return '/bills/' + encodeURIComponent(id) + '/invoice'; }
    },
    receipt: {
      what: 'receipt',
      label: 'Receipt',
      said: 'Print the receipt for this payment. A second one is marked DUPLICATE.',
      path: function (id) { return '/payments/' + encodeURIComponent(id) + '/receipt'; }
    },
    dispensing: {
      what: 'prescription',
      label: 'Prescription',
      said: 'Print the slip the patient carries to the pharmacy.',
      path: function (id) { return '/prescriptions/' + encodeURIComponent(id) + '/print'; }
    },
    shifts: {
      what: 'shift summary',
      label: 'Summary',
      said: 'Print this till\'s shift summary, for signing and filing.',
      path: function (id) { return '/shifts/' + encodeURIComponent(id) + '/summary'; }
    }
  };

  function printable(screen) {
    return Object.prototype.hasOwnProperty.call(PRINTABLE, screen) ? PRINTABLE[screen] : null;
  }

  /* A Print button for one record of a printable kind. */
  function printButton(kind, id, small) {
    var button = el('button', 'btn' + (small ? ' btn-small btn-quiet' : ''), kind.label);

    button.type = 'button';
    button.title = kind.said;
    button.addEventListener('click', function (event) {
      /* ON A LIST, THE ROW ITSELF OPENS THE RECORD. Without this, printing a
         receipt would also navigate away from the list the clerk is working
         down — and the toast confirming the print would land on another
         screen. */
      event.stopPropagation();
      issue(kind.path(id), button, kind.what);
    });

    return button;
  }

  function issue(path, button, what) {
    busy(button, true);

    api('POST', path)
      .then(function (doc) { delivered(doc, what); })
      .catch(function (error) { toast('bad', error.message, error.requestId); })
      .then(function () { busy(button, false); });
  }

  /*
   * Say what became of the paper.
   *
   * THE TWO OUTCOMES GET DIFFERENT TREATMENT ON PURPOSE. A document that
   * printed needs a line of confirmation and nothing else — forty of those a
   * morning must not each cost a click. A document that did NOT print needs the
   * screen, because somebody is standing at the counter waiting for it and the
   * clerk has a decision to make.
   */
  function delivered(doc, what) {
    if (doc.delivered) {
      toast(
        doc.isDuplicate ? 'warn' : 'good',
        doc.isDuplicate
          ? 'Reprinted on ' + (doc.printer || 'the printer') + ' — copy ' + doc.copy
            + ', marked DUPLICATE.'
          : 'Printed on ' + (doc.printer || 'the printer') + '.');

      if (state.view === 'node') { refreshNode(); }

      return;
    }

    preview(doc, what);
  }

  /*
   * The printer did not take it. Show what it said and what can be done.
   *
   * THE DOCUMENT IS NOT LOST AND THE DIALOG SAYS SO. It has been rendered,
   * logged and parked in the node's spool, so the honest sentence is "it is
   * waiting", not "it failed" — PRN-5's "never loses the sale" is only worth
   * anything if the person at the counter is told which of the two it is.
   */
  function preview(doc, what) {
    var dialog = $('print-dialog');
    var body = clear($('print-body'));

    $('print-title').textContent = 'The ' + what + ' has not printed';

    body.appendChild(el('p', 'bad', doc.problem || 'The printer did not take it.'));

    if (doc.jobId) {
      body.appendChild(el('p', null,
        'It is saved on this computer and will print as soon as the printer takes it. '
        + 'You can find it under This node → Waiting to print.'));
    }

    if (doc.isDuplicate) {
      body.appendChild(el('p', 'warn', 'This is copy ' + doc.copy + ' and is marked DUPLICATE.'));
    }

    body.appendChild(sheet(doc));

    var actions = clear($('print-actions'));

    if (doc.jobId) {
      var again = el('button', 'btn', 'Try the printer again');
      again.type = 'button';
      again.addEventListener('click', function () { retryJob(doc.jobId, again, what); });
      actions.appendChild(again);
    }

    /*
     * THE BROWSER, AS THE FALLBACK IT SHOULD ALWAYS HAVE BEEN. A branch on its
     * first morning has no printer configured and still has to hand the patient
     * a card; a branch whose thermal printer has died still has an office
     * printer down the corridor. One dialog is a fair price for either.
     */
    var here = el('button', 'btn btn-quiet', 'Print with this computer');
    here.type = 'button';
    here.addEventListener('click', function () { browserPrint(doc); });
    actions.appendChild(here);

    var close = el('button', 'btn btn-quiet', 'Close');
    close.type = 'button';
    close.addEventListener('click', function () { closePrint(); });
    actions.appendChild(close);

    if (typeof dialog.showModal === 'function') { dialog.showModal(); }
    else { dialog.setAttribute('open', 'open'); }
  }

  function closePrint() {
    var dialog = $('print-dialog');

    if (typeof dialog.close === 'function' && dialog.open) { dialog.close(); }
    else { dialog.removeAttribute('open'); }
  }

  /*
   * The document as the paper has it.
   *
   * ONE <pre> AND textContent. The server has already done the layout — column
   * arithmetic, wrapping, the DUPLICATE banner — at the width of the printer it
   * was aimed at, so re-laying it out here would be a second layout engine that
   * disagrees with the paper.
   */
  function sheet(doc) {
    var pre = el('pre', 'print-sheet');

    pre.textContent = (doc.lines || []).join('\n');

    return pre;
  }

  /*
   * Put the document on the page, print it, and take it off again.
   *
   * EMPTIED AFTERWARDS, which is not tidiness. The print subtree is positioned
   * off-screen rather than display:none — a hidden subtree is not laid out and
   * some browsers then print it blank — so anything left in it stays in the
   * DOM, and the NEXT print would stack two documents on one page.
   *
   * THE CLEAN-UP IS ON A TIMER AND NOT ON afterprint. Firefox and Safari have
   * both historically skipped that event, and a document left behind is worse
   * than one removed a moment early: window.print() is synchronous in every
   * engine that matters, so by the time the timeout runs the dialogue has had
   * the markup.
   */
  function browserPrint(doc) {
    var box = clear($('print-doc'));

    box.appendChild(sheet(doc));

    closePrint();
    window.print();

    setTimeout(function () { clear(box); }, 1000);
  }

  /* ── Printers ──────────────────────────────────────────────────────────────
   *
   * PRN-6: "per-PC default printer". This screen is what makes
   * hms_print_log.printer mean something — before the node owned delivery that
   * column was a hard-coded null, because a browser's print dialogue never
   * tells the page which printer it chose.
   *
   * ADMIN ONLY, AND NOT BECAUSE HARDWARE FEELS TECHNICAL. A printer's address
   * decides where the hospital's receipts come out: pointed at a machine in
   * another office, every receipt prints where nobody is standing; pointed at a
   * folder, they stop printing while still being logged as issued. That is a
   * money-handling setting wearing a technician's clothes, and the server
   * refuses it below 'admin' whatever this file draws.
   */

  function renderPrinters() {
    var box = clear($('printers-card'));

    if (!may('admin', 'view')) { return; }

    nodeApi('GET', '/printers').then(function (answer) {
      var printers = (answer && answer.printers) || [];
      var card = el('div', 'card');

      card.appendChild(el('h3', null, 'Printers'));

      if (!printers.length) {
        /* THE EMPTY STATE IS THE IMPORTANT ONE. With nothing here every card
           and slip falls back to the browser's dialogue, which works but costs
           a click per patient — so the card has to say what to do, not just
           that there is nothing. */
        card.appendChild(el('p', null,
          'No printer is set up, so documents are printed through this browser’s own '
          + 'print dialogue. Add the reception printer to print without one.'));
      } else {
        var list = el('div', 'rows');

        printers.forEach(function (printer) { list.appendChild(printerRow(printer)); });

        card.appendChild(list);
      }

      if (may('admin', 'all')) {
        var add = el('button', 'btn', 'Add a printer');
        add.type = 'button';
        add.addEventListener('click', function () { printerForm(null); });

        var actions = el('div', 'actions');
        actions.appendChild(add);
        card.appendChild(actions);
      }

      box.appendChild(card);
    }).catch(function () {
      /* SILENT, like the other cards on this screen. */
    });
  }

  function printerRow(printer) {
    var row = el('div', 'row');
    var main = el('div', 'row-main');
    var name = el('b', null, printer.name);

    main.appendChild(name);

    if (printer.isDefault) { main.appendChild(el('span', 'lbl', ' — default for ' + printer.role)); }
    if (!printer.isEnabled) { main.appendChild(el('span', 'lbl warn', ' — switched off')); }

    main.appendChild(el('div', 'row-when',
      (printer.modelLabel || printer.model || 'printer') + ' — '
      + printer.transport + ' — ' + printer.address
      + ' — ' + printer.paper + ' (' + printer.width + ' columns)'));

    /*
     * BOTH OUTCOMES, AND THE SUCCESS DOES NOT HIDE THE FAILURE. "It worked at
     * 08:14 and failed at 08:19" is a paper jam; "it has never worked and failed
     * at 08:19" is almost always a wrong address. Those want different people,
     * and collapsing them to one line loses the distinction.
     */
    if (printer.lastOkAt) {
      main.appendChild(el('div', 'row-when', 'last printed ' + since(printer.lastOkAt)));
    }

    if (printer.lastError) {
      main.appendChild(el('div', 'row-when bad',
        'last failure ' + since(printer.lastErrorAt) + ' — ' + printer.lastError));
    }

    row.appendChild(main);

    if (may('admin', 'all')) {
      var actions = el('div', 'row-actions');

      var test = el('button', 'btn btn-small', 'Test');
      test.type = 'button';
      test.title = 'Print a page that says how this printer is set up.';
      test.addEventListener('click', function () { testPrinter(printer, test); });
      actions.appendChild(test);

      var edit = el('button', 'btn btn-small btn-quiet', 'Change');
      edit.type = 'button';
      edit.addEventListener('click', function () { printerForm(printer); });
      actions.appendChild(edit);

      var drop = el('button', 'btn btn-small btn-quiet', 'Remove');
      drop.type = 'button';
      drop.addEventListener('click', function () { removePrinter(printer, drop); });
      actions.appendChild(drop);

      row.appendChild(actions);
    }

    return row;
  }

  /*
   * The add/change form.
   *
   * THE CHOICES COME FROM THE SERVER, not from a list in this file. Which
   * transports and papers a build understands is decided by what the node can
   * actually reach, so a console carrying its own copy would offer an option
   * that fails at the moment a patient is waiting for a receipt.
   */
  function printerForm(printer) {
    nodeApi('GET', '/printers/options').then(function (options) {
      var editing = printer || {};
      var dialog = $('printer-dialog');
      var body = clear($('printer-body'));

      $('printer-title').textContent = printer ? 'Change ' + printer.name : 'Add a printer';

      var models = options.models || [];

      var fields = {
        name: boxField(body, 'Name', 'text', editing.name || '',
          'What staff call it — "Front desk thermal".'),
        role: choice(body, 'Used for', options.roles, editing.role || 'receipt',
          'Receipts and slips go to a receipt printer; lab sheets and reports to a report printer.'),
        /* THE QUESTION SOMEBODY AT A RECEPTION DESK CAN ANSWER. The printer in
           front of them has a name on the case; 'roll80' does not appear
           anywhere on it. Choosing the make fills in the paper, the cut and the
           drawer, and every one of them can still be changed afterwards — the
           next branch will buy something that is not on this list. */
        model: choice(body, 'Make', modelOptions(models), editing.model || defaultModel(models),
          ''),
        transport: choice(body, 'Reached by', options.transports, editing.transport || 'tcp',
          'A networked printer is the one to prefer: no driver on any workstation.'),
        address: boxField(body, 'Address', 'text', editing.address || '', ''),
        paper: choice(body, 'Paper', options.papers, editing.paper || 'roll80',
          'The width the document is laid out for. Get this wrong and every line wraps.'),
        /* A NEW PRINTER IS THE DEFAULT, because the commonest case by far is a
           branch adding its only one. The registry unsets the others of that
           role, so saying yes twice cannot leave two. */
        isDefault: check(body, 'Use this one by default for its role',
          printer ? editing.isDefault : true),
        isEnabled: check(body, 'In service', printer ? editing.isEnabled : true),
        cutPaper: check(body, 'Cut the paper after each document',
          printer ? editing.cutPaper : true),
        openDrawer: check(body, 'Open the cash drawer', printer ? editing.openDrawer : false),
      };

      /*
       * What the chosen make implies.
       *
       * ON CHANGE IT FILLS; ON FIRST DRAW IT ONLY EXPLAINS. Opening an existing
       * printer must not overwrite a paper somebody set on purpose — a branch
       * that put 58mm rolls in an 80mm printer has a reason — so the paper and
       * the transport are only written when the make is actually changed.
       *
       * A BOX THE PRINTER CANNOT OBEY IS DISABLED RATHER THAN HIDDEN. Hiding it
       * would leave an operator looking for a cut setting that the screen had
       * silently removed; disabled with a sentence says the printer has no
       * cutter, which is the fact they need.
       */
      function describeModel(chosen) {
        var picked = null;

        models.forEach(function (option) {
          if (option.id === fields.model.input.value) { picked = option; }
        });

        if (!picked) { return; }

        if (chosen) {
          fields.paper.input.value = picked.paper;

          /* THE TRANSPORT IS A SUGGESTION AND ONLY FOR A NEW PRINTER. A USB
             Xprinter is a Windows queue and a network one is an address; which
             of the two a branch bought is not knowable from the make, so it is
             offered rather than imposed, and never moved under somebody who is
             editing a printer that already works. */
          if (!printer) {
            fields.transport.input.value = picked.transport;
            describeAddress();
          }
        }

        fields.model.hint.textContent = picked.hint || '';

        fields.cutPaper.input.disabled = !picked.hasCutter;
        fields.cutPaper.hint.textContent = picked.hasCutter
          ? ''
          : 'This make has no cutter. The paper feeds out to be torn off.';

        if (!picked.hasCutter) { fields.cutPaper.input.checked = false; }

        fields.openDrawer.input.disabled = !picked.hasDrawer;
        fields.openDrawer.hint.textContent = picked.hasDrawer
          ? 'The drawer is wired to the printer, so it opens as the receipt prints.'
          : 'This make has no cash drawer socket.';

        if (!picked.hasDrawer) { fields.openDrawer.input.checked = false; }
      }

      fields.model.input.addEventListener('change', function () { describeModel(true); });

      /* THE HINT FOLLOWS THE TRANSPORT, because the same box means three
         different things and a wrong address reports as "offline" for ever. */
      function describeAddress() {
        var hint = {
          tcp: 'The printer’s address on the network — 10.0.0.31, or 10.0.0.31:'
            + options.rawPort + ' for a second printer on a print server.',
          windows: 'The Windows printer name, exactly as Printers & scanners shows it.',
          cups: 'The print queue name.',
          folder: 'A folder on this computer. Documents are saved there as PDFs instead of printed.'
        };

        fields.address.hint.textContent = hint[fields.transport.input.value] || '';
        fields.find.hidden = ['windows', 'cups'].indexOf(fields.transport.input.value) < 0;

        /*
         * AND THE DISCOVERED LIST GOES AWAY WITH IT. "Find printers" replaces
         * the address box with a list of this machine's queues; switching the
         * transport to tcp afterwards would otherwise leave a dropdown of
         * Windows queue names standing where a network address belongs, and
         * whichever one was showing would be saved as the address.
         */
        if (fields.address.input.tagName === 'SELECT') {
          var box = el('input');

          box.type = 'text';
          box.id = fields.address.input.id;
          fields.address.input.parentNode.replaceChild(box, fields.address.input);
          fields.address.input = box;
        }
      }

      /* NOBODY SHOULD TYPE A QUEUE NAME. A misspelled one fails at the moment a
         patient is waiting; offering the list turns that into a choice. */
      var find = el('button', 'btn btn-small btn-quiet', 'Find printers on this computer');
      find.type = 'button';
      find.addEventListener('click', function () { discover(fields, find); });
      body.appendChild(find);
      fields.find = find;

      fields.transport.input.addEventListener('change', describeAddress);
      describeAddress();
      describeModel(false);

      var actions = clear($('printer-actions'));

      var save = el('button', 'btn', printer ? 'Save' : 'Add');
      save.type = 'button';
      save.addEventListener('click', function () { savePrinter(editing.id || '', fields, save); });
      actions.appendChild(save);

      var close = el('button', 'btn btn-quiet', 'Cancel');
      close.type = 'button';
      close.addEventListener('click', function () { closePrinterForm(); });
      actions.appendChild(close);

      if (typeof dialog.showModal === 'function') { dialog.showModal(); }
      else { dialog.setAttribute('open', 'open'); }
    }).catch(function (error) { toast('bad', error.message, error.requestId); });
  }

  function closePrinterForm() {
    var dialog = $('printer-dialog');

    if (typeof dialog.close === 'function' && dialog.open) { dialog.close(); }
    else { dialog.removeAttribute('open'); }
  }

  /*
   * The form controls, built the way the rest of this console builds them.
   *
   * div.field > label + control + small.hint, which is the markup the triage
   * dialog already uses and the stylesheet already knows. Inventing a second
   * set of field classes for one screen is how a console ends up looking like
   * two consoles.
   */
  /* NOT `field`: that name is the column helper near the grid, and a second
     function declaration of it here replaced that one for the whole console,
     so every record page threw "reading 'toLowerCase'" before it drew. */
  function boxField(parent, name, type, value, hint) {
    var wrap = el('div', 'field');

    var input = el('input');
    input.type = type;
    input.value = value || '';
    input.id = 'pf-' + name.toLowerCase().replace(/[^a-z0-9]+/g, '-');

    var caption = el('label', null, name);
    caption.setAttribute('for', input.id);

    var note = el('small', 'hint', hint || '');

    wrap.appendChild(caption);
    wrap.appendChild(input);
    wrap.appendChild(note);
    parent.appendChild(wrap);

    return { input: input, hint: note };
  }

  function choice(parent, name, values, value, hint) {
    var wrap = el('div', 'field');
    var select = el('select');

    select.id = 'pf-' + name.toLowerCase().replace(/[^a-z0-9]+/g, '-');

    /* EITHER BARE WORDS OR {value, text}. The vocabularies — roles,
       transports, papers — are single words this console can title-case
       itself; a printer MAKE cannot be, because 'xprinter-80' is an identifier
       and 'Xprinter 80mm (XP-80, XP-Q200, XP-N160)' is what is written on the
       box. The server sends both, and the words shown are always the server's.
       */
    (values || []).forEach(function (option) {
      var id = (option && option.value !== undefined) ? option.value : option;
      var text = (option && option.text !== undefined) ? option.text : label(option);
      var item = el('option', null, text);

      item.value = id;
      if (id === value) { item.selected = true; }
      select.appendChild(item);
    });

    var caption = el('label', null, name);
    caption.setAttribute('for', select.id);

    var note = el('small', 'hint', hint || '');

    wrap.appendChild(caption);
    wrap.appendChild(select);
    wrap.appendChild(note);
    parent.appendChild(wrap);

    /* THE HINT IS RETURNED, NOT LOOKED UP AFTERWARDS. A caller that rewrites it
       — the Make field does, from the server's own sentence — would otherwise
       walk the DOM from the select, and the next person to add an element to
       this wrapper would silently rewrite the wrong one. */
    return { input: select, hint: note };
  }

  /*
   * The printer makes, as a dropdown reads them.
   *
   * THE LABELS ARE THE SERVER'S. 'xprinter-80' is what is stored and
   * 'Xprinter 80mm (XP-80, XP-Q200, XP-N160)' is what is written on the case;
   * this console must not hold its own copy of the second, or a node running a
   * newer build would show a make under the wrong name.
   */
  function modelOptions(models) {
    return (models || []).map(function (model) {
      return { value: model.id, text: model.label };
    });
  }

  /* The first make on the list, which the server orders by what branches buy. */
  function defaultModel(models) {
    return (models && models.length) ? models[0].id : '';
  }

  function check(parent, name, value, hint) {
    var wrap = el('div', 'field field-check');

    /* THE LABEL WRAPS THE BOX, so the words are part of the hit target. A
       checkbox on its own is a 13-pixel target on a reception touchscreen. */
    var caption = el('label');
    var input = el('input');

    input.type = 'checkbox';
    input.checked = !!value;

    caption.appendChild(input);
    caption.appendChild(el('span', null, name));
    wrap.appendChild(caption);

    /* A HINT, SO A BOX THAT CANNOT BE TICKED SAYS WHY. A 58mm desk printer has
       no cutter and no drawer socket; greying the box out without a reason
       reads as a fault in the console. */
    var note = el('small', 'hint', hint || '');

    wrap.appendChild(note);
    parent.appendChild(wrap);

    return { input: input, hint: note };
  }

  function discover(fields, button) {
    busy(button, true);

    nodeApi('POST', '/printers/discover', { transport: fields.transport.input.value })
      .then(function (answer) {
        var queues = (answer && answer.queues) || [];

        if (!queues.length) {
          toast('warn', 'This computer reports no print queues of that kind.');

          return;
        }

        /* REPLACED WITH A LIST, so the value cannot be misspelled at all. */
        var wrap = fields.address.input.parentNode;
        var select = el('select');

        queues.forEach(function (queue) {
          var item = el('option', null, queue);
          item.value = queue;
          if (queue === fields.address.input.value) { item.selected = true; }
          select.appendChild(item);
        });

        wrap.replaceChild(select, fields.address.input);
        fields.address.input = select;

        toast('good', queues.length + ' printer(s) found.');
      })
      .catch(function (error) { toast('bad', error.message, error.requestId); })
      .then(function () { busy(button, false); });
  }

  function savePrinter(id, fields, button) {
    busy(button, true);

    nodeApi('POST', '/printers', {
      id: id,
      name: fields.name.input.value,
      role: fields.role.input.value,
      transport: fields.transport.input.value,
      address: fields.address.input.value,
      paper: fields.paper.input.value,
      model: fields.model.input.value,
      isDefault: fields.isDefault.input.checked,
      isEnabled: fields.isEnabled.input.checked,
      cutPaper: fields.cutPaper.input.checked,
      openDrawer: fields.openDrawer.input.checked
    })
      .then(function (saved) {
        closePrinterForm();
        toast('good', saved.name + ' saved. Print a test page to check it.');
        refreshNode();
      })
      .catch(function (error) {
        /* FIELD ERRORS ARE SHOWN ALL AT ONCE, as the server reports them. An
           operator setting a printer up is at a form; one mistake at a time is
           four round trips. */
        toast('bad', fieldProblems(error) || error.message, error.requestId);
        busy(button, false);
      });
  }

  function fieldProblems(error) {
    if (!error.fields) { return null; }

    var said = [];

    Object.keys(error.fields).forEach(function (key) { said.push(error.fields[key]); });

    return said.join(' ');
  }

  function testPrinter(printer, button) {
    busy(button, true);

    nodeApi('POST', '/printers/' + encodeURIComponent(printer.id) + '/test', {})
      .then(function (page) {
        if (page.delivered) {
          toast('good', 'A test page was sent to ' + printer.name + '.');
        } else {
          /* THE PREVIEW IS THE DIAGNOSIS. The page prints the address and the
             width the node thinks this printer has, so a page in somebody's
             hand either matches the screen or names the mistake. */
          preview(page, 'test page');
        }

        refreshNode();
      })
      .catch(function (error) { toast('bad', error.message, error.requestId); })
      .then(function () { busy(button, false); });
  }

  function removePrinter(printer, button) {
    if (!window.confirm(
      'Remove ' + printer.name + '?\n\n'
      + 'Documents aimed at it will fall back to another printer for the same job, '
      + 'or to this browser’s print dialogue.')) {
      return;
    }

    busy(button, true);

    nodeApi('POST', '/printers/' + encodeURIComponent(printer.id) + '/remove', {})
      .then(function (result) {
        toast(
          result && result.removed ? 'good' : 'warn',
          result && result.removed ? printer.name + ' was removed.' : 'It was already gone.');

        refreshNode();
      })
      .catch(function (error) {
        toast('bad', error.message, error.requestId);
        busy(button, false);
      });
  }

  /* ── Waiting to print ──────────────────────────────────────────────────────
   *
   * PRN-5, AS A SCREEN. A document whose printer was switched off is rendered,
   * logged and parked. Without somewhere to see that, "it never loses the sale"
   * means the bytes are in a table nobody opens.
   */

  function renderPrintQueue() {
    var box = clear($('print-queue-card'));

    api('GET', '/print/waiting').then(function (queue) {
      var jobs = (queue && queue.jobs) || [];

      if (!jobs.length) { return; }

      var card = el('div', 'card');

      card.appendChild(el('h3', null,
        jobs.length === 1 ? 'One document is waiting to print' : jobs.length + ' documents are waiting to print'));

      card.appendChild(el('p', null,
        'These have been issued and recorded. They will come out as soon as the printer takes them.'));

      var list = el('div', 'rows');

      jobs.forEach(function (job) {
        var row = el('div', 'row');
        var main = el('div', 'row-main');

        main.appendChild(el('b', null, label(job.document)
          + (job.copy > 1 ? ' — copy ' + job.copy : '')));

        main.appendChild(el('div', 'row-when',
          'waiting since ' + since(job.queuedAt)
          + (job.printer ? ' — ' + job.printer : '')
          + (job.attempts ? ' — ' + job.attempts + ' attempt(s)' : '')));

        if (job.lastError) { main.appendChild(el('div', 'row-when bad', job.lastError)); }

        row.appendChild(main);

        var actions = el('div', 'row-actions');

        var retry = el('button', 'btn btn-small', 'Try again');
        retry.type = 'button';
        retry.addEventListener('click', function () { retryJob(job.id, retry, label(job.document)); });
        actions.appendChild(retry);

        /*
         * GIVING UP IS THE ADMINISTRATOR'S, because it VOIDS the print log row
         * — which is what makes the next attempt an original rather than a
         * DUPLICATE. Anybody may retry; only an admin may decide a document was
         * never issued.
         */
        if (may('admin', 'all')) {
          var drop = el('button', 'btn btn-small btn-quiet', 'Give up on it');
          drop.type = 'button';
          drop.addEventListener('click', function () { abandonJob(job, drop); });
          actions.appendChild(drop);
        }

        row.appendChild(actions);
        list.appendChild(row);
      });

      card.appendChild(list);
      box.appendChild(card);
    }).catch(function () {
      /* SILENT, like the sessions card. An extra on a screen whose job is the
         sync state must not turn "This node" into an error page. */
    });
  }

  function retryJob(jobId, button, what) {
    busy(button, true);

    api('POST', '/print/waiting/' + encodeURIComponent(jobId) + '/retry', {})
      .then(function (doc) {
        if (doc && doc.delivered) {
          closePrint();
          toast('good', 'Printed on ' + (doc.printer || 'the printer') + '.');
        } else {
          toast('warn', (doc && doc.problem) || 'The printer still did not take it.');
        }

        if (state.view === 'node') { refreshNode(); }
      })
      .catch(function (error) { toast('bad', error.message, error.requestId); })
      .then(function () { busy(button, false); });
  }

  function abandonJob(job, button) {
    if (!window.confirm(
      'Give up on this ' + label(job.document) + '?\n\n'
      + 'It will be recorded as never printed, so printing it again will produce an '
      + 'original rather than a copy marked DUPLICATE.')) {
      return;
    }

    busy(button, true);

    api('POST', '/print/waiting/' + encodeURIComponent(job.id) + '/abandon', {})
      .then(function (result) {
        toast(
          result && result.abandoned ? 'good' : 'warn',
          result && result.abandoned
            ? 'Given up on. Printing it again will produce an original.'
            : 'That document was no longer waiting.');

        refreshNode();
      })
      .catch(function (error) {
        toast('bad', error.message, error.requestId);
        busy(button, false);
      });
  }

  function busy(button, yes) {
    if (!button) { return; }

    button.disabled = yes;
  }

  /* ── This node ────────────────────────────────────────────────────────── */

  function refreshNode(background) {
    return api('GET', '/sync/status', undefined, background).then(function (status) {
      renderChip(status);
      renderNodePanel(status);
    }).catch(function (error) {
      renderChip(null);
      clear($('node-panel')).appendChild(el('div', 'empty', error.message));
    });
  }

  /* ── ALERTS: A COUNT BESIDE THE MENU ROW, AND A SOUND WHEN ONE ARRIVES ───
   *
   * Item 5 of the 20 December change requests: "Show an unread count beside
   * Alerts, updating in real time and clearing once read. Add a short, soft
   * notification sound when a new alert arrives."
   *
   * THE COUNT IS THE SCREEN'S OWN QUERY, NOT A SECOND ONE. `notifications`
   * already declares what unread-for-me means — read_at is null, and addressed
   * either to this person or to a role they hold — and asking for one row of
   * it hands back `total`, a real COUNT(*) rather than the size of a page. A
   * separate counting endpoint would be a second definition of the same
   * sentence, and the two would drift: the cloud measured exactly that, a
   * badge that said fifty because it was counting a capped page.
   *
   * It therefore CLEARS ITSELF. Marking an alert read takes the row out of the
   * query, so the next poll counts one fewer with nothing here to remember.
   */
  var alertState = { seen: null };

  function refreshAlerts(background) {
    if (!state.token) { return Promise.resolve(); }

    return api('GET', '/console/screens/notifications?page=1&size=1', undefined, background)
      .then(function (view) {
        showAlertCount(view && typeof view.total === 'number' ? view.total : 0);
      })
      .catch(function () {
        /* SILENT, AND THE BADGE IS LEFT ALONE. A failed poll is not "no alerts
           waiting" — zeroing it here would tell a nurse her queue was clear
           because the request timed out. */
      });
  }

  function showAlertCount(unread) {
    var link = document.querySelector('#side-tree .side-link[data-screen="notifications"]');

    if (link) {
      var badge = link.querySelector('.side-count');

      if (unread > 0) {
        if (!badge) {
          badge = el('span', 'side-count');
          link.appendChild(badge);
        }

        /* 99+ RATHER THAN A FOURTH DIGIT. The row is 232px wide and the exact
           number past a hundred is not a number anybody acts on. */
        badge.textContent = unread > 99 ? '99+' : String(unread);
      } else if (badge) {
        badge.parentNode.removeChild(badge);
      }
    }

    /* ── THE SOUND: ON A RISE, AND NEVER ON THE FIRST VALUE ────────────────
     *
     * Somebody opening a console to four waiting alerts is reading a list, not
     * being interrupted. A chime there is noise at a reception desk every time
     * the tab is reopened, which is how a notification sound gets switched off
     * for good — and then the one that mattered is silent too.
     */
    var was = alertState.seen;

    alertState.seen = unread;

    if (was !== null && unread > was) { chime(); }
  }

  /*
   * A short, soft two-note chime, synthesised rather than fetched.
   *
   * NO ASSET, BECAUSE NO ASSET MAY REACH THE INTERNET and shipping a .wav is
   * another file to embed, serve and cache-bust for a third of a second of
   * sound. Two sine tones through a gain ramp is the same notification sound
   * the cloud makes.
   *
   * A BROWSER REFUSES AN AudioContext THAT NO GESTURE ASKED FOR, and a refused
   * one stays refused — so this is created lazily, on the first chime after
   * somebody has signed in, which is itself a gesture. Every failure here is
   * swallowed: a console that cannot make a sound must still show the badge.
   */
  var audio = null;

  function chime() {
    try {
      var Ctor = window.AudioContext || window.webkitAudioContext;

      if (!Ctor) { return; }

      if (!audio) { audio = new Ctor(); }

      if (audio.state === 'suspended') { audio.resume(); }

      var now = audio.currentTime;

      [880, 1174.7].forEach(function (hz, i) {
        var osc = audio.createOscillator();
        var gain = audio.createGain();

        osc.type = 'sine';
        osc.frequency.value = hz;

        /* RAMPED, NOT SWITCHED. A square-edged gate on a sine tone is a click,
           which at a ward station reads as a fault rather than a message. */
        var at = now + i * 0.12;

        gain.gain.setValueAtTime(0, at);
        gain.gain.linearRampToValueAtTime(0.06, at + 0.015);
        gain.gain.exponentialRampToValueAtTime(0.0001, at + 0.22);

        osc.connect(gain).connect(audio.destination);
        osc.start(at);
        osc.stop(at + 0.24);
      });
    } catch (e) {
      /* An audio device that is missing, muted or refused is not an error the
         person signing in needs to hear about. */
    }
  }

  function refreshChip(background) {
    return api('GET', '/sync/status', undefined, background)
      .then(renderChip)
      .catch(function () { renderChip(null); });
  }

  function renderChip(status) {
    var dot = $('sync-dot');
    var text = $('sync-label');

    if (!status) {
      dot.className = 'dot';
      text.textContent = 'unknown';
      return;
    }

    if (!status.peerConfigured) {
      dot.className = 'dot is-warn';
      text.textContent = 'no cloud';
    } else if (status.lastError) {
      dot.className = 'dot is-bad';
      text.textContent = 'sync failing';
    } else if (status.isStale) {
      dot.className = 'dot is-warn';
      text.textContent = 'out of date';
    } else if (status.pendingRecords > 0) {
      dot.className = 'dot is-good';
      text.textContent = status.pendingRecords + ' to send';
    } else {
      dot.className = 'dot is-good';
      text.textContent = 'in sync';
    }
  }

  function renderNodePanel(status) {
    var panel = clear($('node-panel'));
    var facts = el('dl', 'facts');

    facts.appendChild(fact('Branch', status.branchCode || '—'));
    /* "configured" ANSWERS A QUESTION NOBODY ASKED. What the person standing
       here wants to know is whether the line is up right now, and the sync
       status already knows: a successful sync is the only proof there is. */
    facts.appendChild(fact('Cloud',
      !status.peerConfigured
        ? 'not set up — this node cannot sync or sign anybody in'
        : (status.lastSuccessAt
            ? 'reached ' + since(status.lastSuccessAt)
            : 'set up, but this node has never reached it')));
    facts.appendChild(fact('Records waiting to send', String(status.pendingRecords || 0)));
    facts.appendChild(fact('Last successful sync',
      status.lastSuccessAt ? exact(status.lastSuccessAt) + ' (' + since(status.lastSuccessAt) + ')' : 'never'));
    facts.appendChild(fact('Out of date', status.isStale ? 'yes' : 'no'));

    if (status.rejectedRecords) {
      var refused = fact('Rows one side refused', String(status.rejectedRecords));
      refused.lastChild.className = 'is-bad';
      facts.appendChild(refused);
    }

    if (status.lastError) {
      var row = fact('Last error', status.lastError
        + (status.lastErrorAt ? ' (' + since(status.lastErrorAt) + ')' : ''));
      row.lastChild.className = 'is-bad';
      facts.appendChild(row);
    }

    panel.appendChild(facts);

    /*
     * THE REVISION COUNTERS, OUT OF THE WAY.
     *
     * "Local revision 109 / Sent up to 94 / Received up to 519" sat in the
     * same list as "Records waiting to send" and "Last successful sync", and
     * there is no decision anybody in a clinic makes on them. They are support
     * numbers — the first thing to ask for when sync is misbehaving — so they
     * stay, behind a disclosure that says what they are for.
     */
    var details = el('details', 'more');
    var summary = el('summary', null, 'Details for support');
    details.appendChild(summary);

    var inner = el('dl', 'facts');
    inner.appendChild(fact('Local revision', String(status.currentRev || 0)));
    inner.appendChild(fact('Sent up to', String(status.pushedThrough || 0)));
    inner.appendChild(fact('Received up to', String(status.pulledThrough || 0)));
    details.appendChild(inner);
    panel.appendChild(details);

    if (state.user) {
      var who = el('div', 'row-actions');
      who.appendChild(el('span', 'lbl', 'Signed in as'));
      who.appendChild(el('span', null, (state.user.fullName || state.user.username)
        + ((state.user.roles && state.user.roles.length) ? ' — ' + state.user.roles.join(', ') : '')));
      panel.appendChild(who);
    }

    /*
     * WHAT THIS PERSON MAY REACH, from the server's own matrix.
     *
     * Not decoration. "Why can I not see the register tab" is the support call
     * this screen answers without anybody having to go and read SRS 3.2, and it
     * is the SERVER'S answer — so if it disagrees with what the console drew,
     * that is visible here rather than being argued about.
     */
    /*
     * ONLY WHAT THIS CONSOLE CAN ACTUALLY OPEN.
     *
     * The raw matrix row was printed verbatim, so a lab technician was told she
     * may reach "bloodbank (create), coding (view), procurement (view)" and a
     * records officer got fifteen entries including "dhis2 (all)" — modules
     * this node has no screen for and will not grow one. Three tabs, fifteen
     * promises. A person who reads that goes looking for screens that do not
     * exist, and the one useful thing the list does — answering "why can I not
     * see Register" — is buried in the noise.
     *
     * NODE_MODULES is what this console actually draws. Anything else the
     * cloud grants is real, and belongs on the cloud's own screens.
     */
    var reachable = NODE_MODULES.filter(function (name) {
      return (state.permissions || {})[name];
    });

    if (reachable.length) {
      var what = el('div', 'row-actions');
      what.appendChild(el('span', 'lbl', 'On this console you may'));
      what.appendChild(el('span', null, reachable.map(function (name) {
        return (NODE_MODULE_LABEL[name] || name) + ' (' + state.permissions[name] + ')';
      }).join(', ')));
      panel.appendChild(what);
    }

    renderRejects(status);
    renderSessions();
    renderPrintQueue();
    renderPrinters();
  }

  /* ── Who else is signed in on this machine ───────────────────────────────
   *
   * THE SHARED-WORKSTATION PROBLEM, AND IT IS THE COMMON CASE. One reception
   * computer is used by three people in a day. Whoever did not sign out is
   * still the author of everything typed after them — their name on the
   * registration, their name in the audit line — and until this screen existed
   * there was no way to see that, let alone end it.
   *
   * BEHIND 'admin', FROM THE SERVER'S MATRIX. Ending somebody else's session is
   * an administrative act; the server refuses it too, and this only decides
   * whether to spend a request asking.
   */
  function renderSessions() {
    var box = clear($('sessions-card'));

    if (!may('admin', 'view')) { return; }

    api('GET', '/auth/sessions').then(function (sessions) {
      var open = sessions || [];

      // ONE SESSION IS THE UNREMARKABLE CASE — this person, alone, on their own
      // machine. A card saying so is a card that trains people not to look.
      if (open.length < 2) { return; }

      var card = el('div', 'card');

      card.appendChild(el('h3', null, open.length + ' people are signed in on this machine'));
      card.appendChild(el('p', null,
        'Everything done in a session is recorded under that person\u2019s name. '
        + 'If somebody has gone home without signing out, end their session.'));

      var list = el('div', 'rows');

      open.forEach(function (session) {
        var row = el('div', 'row');
        var who = el('div', 'row-main');

        who.appendChild(el('b', null, session.fullName || session.username || 'unknown'));

        if (session.isMine) { who.appendChild(el('span', 'lbl', ' \u2014 you')); }

        var where = [];

        if (session.clientName) { where.push(session.clientName); }
        if (session.ip) { where.push(session.ip); }

        who.appendChild(el('div', 'row-when',
          'last used ' + since(session.lastSeenAt)
          + (where.length ? ' \u2014 ' + where.join(', ') : '')));

        row.appendChild(who);

        /*
         * NO BUTTON ON YOUR OWN ROW. Ending your own session from here would
         * look like a tidy-up and would sign you out mid-task; the sign-out in
         * the header is the way to do that deliberately.
         */
        if (!session.isMine && may('admin', 'all')) {
          var end = el('button', 'btn btn-small btn-quiet', 'Sign out');
          end.type = 'button';
          end.addEventListener('click', function () { endSession(session, end); });

          var actions = el('div', 'row-actions');
          actions.appendChild(end);
          row.appendChild(actions);
        }

        list.appendChild(row);
      });

      card.appendChild(list);
      box.appendChild(card);
    }).catch(function () {
      /*
       * SILENT. This card is an extra on a screen whose job is the sync state;
       * a node running an older build, or a server that refuses the action,
       * must not turn "This node" into an error page.
       */
    });
  }

  function endSession(session, button) {
    var who = session.fullName || session.username || 'that person';

    if (!window.confirm('Sign ' + who + ' out of this machine?')) { return; }

    busy(button, true);

    api('POST', '/auth/sessions/' + encodeURIComponent(session.id) + '/end', {})
      .then(function (result) {
        toast(
          result && result.ended ? 'good' : 'warn',
          result && result.ended
            ? who + ' was signed out.'
            : 'That session had already ended.');

        refreshNode();
      })
      .catch(function (error) {
        toast('bad', error.message, error.requestId);
        busy(button, false);
      });
  }

  /* ── Rows one side refused ────────────────────────────────────────────────
   *
   * WHY THIS SCREEN EXISTS AT ALL. A refused row used to be reported in the
   * sync result's `errors` and then forgotten: the next successful exchange
   * cleared `last_error`, so the only trace a patient's registration had been
   * rejected was a line in a toast somebody had already dismissed. They are
   * now kept in node_sync_rejects and this is where they surface.
   *
   * SHOWN ONLY WHEN THERE ARE SOME. A permanently visible card headed "nothing
   * was refused" is a card people stop reading, and this one has to be noticed
   * on the one day it says something.
   */
  function renderRejects(status) {
    var box = clear($('rejects-card'));

    if (!status || !status.rejectedRecords || !may('sync', 'view')) { return; }

    var card = el('div', 'card warn-card');

    card.appendChild(el('h3', null, status.rejectedRecords === 1
      ? 'One row was refused'
      : status.rejectedRecords + ' rows were refused'));

    card.appendChild(el('p', null,
      'These did not cross. They are kept here, so whatever they are they have not '
      + 'been lost — but nothing will retry them until somebody decides what to do.'));

    var list = el('div', 'rows');
    card.appendChild(list);
    box.appendChild(card);

    api('GET', '/sync/rejects?limit=20')
      .then(function (rejects) {
        clear(list);

        (rejects || []).forEach(function (reject) {
          var row = el('div', 'reject-row');

          row.appendChild(el('div', 'reject-why', reject.reason || 'no reason given'));
          row.appendChild(el('div', 'reject-where',
            (reject.direction === 'pull' ? 'coming down' : 'going up')
            + ' · ' + (reject.table || 'unknown table')
            + (reject.rowId ? ' · ' + reject.rowId : '')
            + (reject.occurredAt ? ' · ' + since(reject.occurredAt) : '')));

          if (may('sync', 'all')) {
            var done = el('button', 'btn btn-small btn-quiet', 'Mark dealt with');
            done.type = 'button';
            done.title = 'Hide this from the list. It does NOT retry the row.';
            done.addEventListener('click', function () {
              busy(done, true);

              api('POST', '/sync/rejects/' + encodeURIComponent(reject.id) + '/clear')
                .then(function () { refreshNode(); })
                .catch(function (error) { toast('bad', error.message, error.requestId); })
                .then(function () { busy(done, false); });
            });

            row.appendChild(done);
          }

          list.appendChild(row);
        });
      })
      .catch(function (error) {
        clear(list).appendChild(el('div', 'empty', error.message));
      });
  }

  function syncNow() {
    var button = $('sync-now');
    button.disabled = true;
    button.textContent = 'Syncing…';

    api('POST', '/sync/now').then(function (report) {
      /* The report's own shape is the sync module's; the parts worth saying out
         loud are how much moved. Missing keys are simply not mentioned. */
      var moved = [];
      if (report && report.pushed) { moved.push(report.pushed + ' sent'); }
      if (report && report.pulled) { moved.push(report.pulled + ' received'); }
      toast('good', moved.length ? 'Synced: ' + moved.join(', ') + '.' : 'Synced. Nothing had changed.');
    }).catch(function (error) {
      toast('bad', error.message, error.requestId);
    }).then(function () {
      button.disabled = false;
      button.textContent = 'Sync now';
      refreshNode();
    });
  }

  /* ── Wiring ───────────────────────────────────────────────────────────── */

  function wire() {
    $('signin-form').addEventListener('submit', signIn);

    $('reveal').addEventListener('click', function () {
      var input = $('password');
      var shown = input.type === 'text';
      input.type = shown ? 'password' : 'text';
      this.textContent = shown ? 'Show' : 'Hide';
      this.setAttribute('aria-label', shown ? 'Show password' : 'Hide password');
      input.focus();
    });

    $('signout').addEventListener('click', signOut);

    $('clock-banner-hide').addEventListener('click', function () {
      show($('clock-banner'), false);
    });

    $('edit-save').addEventListener('click', saveEdit);
    $('edit-cancel').addEventListener('click', function () {
      closeDialog($('edit-dialog'));
      state.editing = null;
    });

    /* ENTER SAVES, as it does on every other form here. The dialog's form has
       method="dialog", so without this the browser closes it and nothing is
       sent — which reads as the save having silently failed. */
    $('edit-form').addEventListener('submit', function (event) {
      event.preventDefault();
      saveEdit();
    });

    $('idle-stay').addEventListener('click', staySignedIn);
    $('idle-out').addEventListener('click', function () {
      closeDialog($('idle-dialog'));
      signOut();
    });

    $('tabs').addEventListener('click', function (event) {
      var tab = event.target.closest('.tab');
      if (tab) { goTo(tab.getAttribute('data-view')); }
    });

    /* ── The tree, the generic list, the generic record, the generic form ── */

    $('side-open').addEventListener('click', function () {
      sideOpen($('side').hidden);
    });
    $('side-close').addEventListener('click', function () { sideOpen(false); });
    $('side-scrim').addEventListener('click', function () { sideOpen(false); });

    $('side-tree').addEventListener('click', function (event) {
      var link = event.target.closest('.side-link');
      if (link) { openScreen(link.getAttribute('data-screen'), link.firstChild.textContent); }
    });

    /* THE DRAWER IS ONLY A DRAWER WHILE THE WINDOW IS NARROW. Rotating a tablet
       into landscape must not leave the tree hidden behind a handle that is
       itself now hidden. */
    window.matchMedia('(max-width: 859px)').addEventListener('change', function (event) {
      sideOpen(!event.matches ? true : false);
    });

    $('screen-refresh').addEventListener('click', refreshScreen);
    $('screen-search').addEventListener('click', function () {
      screenState.q = $('screen-q').value.trim();
      screenState.page = 1;
      refreshScreen();
    });
    $('screen-q').addEventListener('keydown', function (event) {
      if (event.key === 'Enter') { event.preventDefault(); $('screen-search').click(); }
    });
    $('screen-q').addEventListener('search', function () {
      if (!this.value.trim() && screenState.q) { $('screen-search').click(); }
    });
    $('screen-voided').addEventListener('change', function () {
      screenState.voided = this.checked;
      screenState.page = 1;
      refreshScreen();
    });
    $('screen-prev').addEventListener('click', function () {
      if (screenState.page > 1) { screenState.page -= 1; refreshScreen(); }
    });
    $('screen-next').addEventListener('click', function () {
      screenState.page += 1;
      refreshScreen();
    });

    $('record-refresh').addEventListener('click', refreshRecord);

    $('form-form').addEventListener('submit', submitForm);
    $('form-cancel').addEventListener('click', function () { closeDialog($('form-dialog')); });

    $('sync-chip').addEventListener('click', function () { goTo('node'); });
    $('sync-now').addEventListener('click', syncNow);
    $('queues-refresh').addEventListener('click', refreshQueues);

    $('register-form').addEventListener('submit', register);
    watchForDuplicates();

    $('theme-toggle').addEventListener('click', cycleTheme);
    $('register-form').addEventListener('reset', function () {
      clearFieldErrors($('register-form'));
      show($('register-notice'), false);
      clear($('register-result'));
      setTimeout(function () { ageMode('years'); }, 0);
    });

    document.querySelectorAll('[data-age]').forEach(function (segment) {
      segment.addEventListener('click', function () {
        ageMode(this.getAttribute('data-age'));
      });
    });

    $('find-form').addEventListener('submit', find);

    /* CLEARING THE BOX IS A WAY BACK, not a dead end. The native search
       control's clear button fires 'search' as well as 'input'. */
    $('term').addEventListener('input', function () {
      if (!this.value.trim()) { clear($('find-results')); renderRecent(); }
    });

    $('visitType').addEventListener('change', routeHint);
    $('skipTriage').addEventListener('change', routeHint);
    $('visit-open').addEventListener('click', openVisit);
    $('visit-cancel').addEventListener('click', closeVisitDialog);

    $('vitals-save').addEventListener('click', saveVitals);
    $('vitals-cancel').addEventListener('click', closeVitalsDialog);
    $('v-weight').addEventListener('input', previewBmi);
    $('v-height').addEventListener('input', previewBmi);

    /* ENTER SAVES, rather than doing nothing. A triage form is typed at speed
       on a numeric keypad and the thumb goes to the big key at the bottom
       right; `method="dialog"` would otherwise close it and discard the lot. */
    $('vitals-form').addEventListener('submit', function (event) {
      event.preventDefault();
      saveVitals();
    });

    /*
     * ENTER MUST OPEN THE VISIT, NOT CANCEL IT. The dialog's form is
     * method="dialog", so an implicit submission from pressing Enter in a field
     * would close the dialog and silently discard the visit — the opposite of
     * what pressing Enter in a filled-in form means everywhere else.
     */
    $('visit-form').addEventListener('submit', function (event) {
      event.preventDefault();
      openVisit();
    });

    /*
     * A queue the user comes back to should be current, not twenty seconds old.
     *
     * STILL BACKGROUND, THOUGH. Bringing a window to the front is not a sign
     * that somebody is working — the local idle clock does not count it either
     * (see noteActivity, which listens for a press and not for a tab) — and if
     * this slid the server's window while the client kept counting down, the two
     * would disagree and the warning dialog would appear over a session that was
     * no longer close to ending.
     */
    document.addEventListener('visibilitychange', function () {
      if (!document.hidden && state.token) {
        if (state.view === 'queues') { refreshQueues(true); }
        refreshChip(true);
      }
    });
  }

  function boot() {
    /* BEFORE wire() AND BEFORE ANYTHING IS DRAWN, so a console set to light on
       a dark machine never flashes dark on the way in. */
    applyTheme(currentTheme());

    /* BEFORE THE FIRST PAINT, from the last sign-in's cache. The sidebar is on
       screen before any request completes, and a menu that turns from white to
       maroon a moment later reads as a fault rather than a setting. */
    applyScheme(currentScheme());
    restoreWhere();

    wire();

    var saved = '';
    try { saved = sessionStorage.getItem(TOKEN_KEY) || ''; } catch (e) { saved = ''; }

    if (!saved) { signedOut(''); return; }

    /*
     * A SAVED TOKEN IS CHECKED, NOT TRUSTED. A reload must not show the console
     * around a session the node has already expired — so the token is resolved
     * against the node before any of this is drawn. This is a local lookup and
     * needs no internet.
     */
    state.token = saved;

    api('GET', '/auth/me')
      .then(function (user) { enterConsole(user, null); })
      .catch(function () { signedOut(''); });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
