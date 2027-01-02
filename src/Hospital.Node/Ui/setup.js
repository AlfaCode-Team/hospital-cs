/*
 * The first-open setup screen.
 *
 * PLAIN JAVASCRIPT, NO BUILD STEP, NO FRAMEWORK, NO CDN — the same rule as the
 * console, and here it matters more: this page runs on a machine that has no
 * branch, no database and quite possibly no route to the internet yet. A page
 * that fetched anything from outside would be blank in exactly the room it
 * exists for. The node's own content policy forbids it anyway.
 *
 * NOTHING FROM THE SERVER IS EVER WRITTEN AS HTML. Branch names come from the
 * cloud, so they are somebody else's input; they go in through textContent.
 *
 * NOTHING IS REMEMBERED IN THE BROWSER. No localStorage, no sessionStorage: the
 * two secrets this page handles — a branch key and an administrator's password
 * — exist in the fields and in one request each, and a reload is meant to lose
 * them.
 */
(function () {
  'use strict';

  function $(id) { return document.getElementById(id); }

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

  function notice(node, kind, message) {
    clear(node);
    node.className = 'notice' + (kind ? ' is-' + kind : '');
    node.appendChild(document.createTextNode(message));
    show(node, true);
  }

  /*
   * THE FIELD NAMES ARE THE SETTINGS FILE'S NAMES, in one table.
   *
   * It is read in both directions — a loaded file fills the boxes, and the
   * boxes are posted as a form — so a renamed input and a renamed variable
   * cannot drift apart in only one of them.
   */
  var FIELDS = [
    ['peer', 'HMS_SYNC_PEER_URL'],
    ['branch-id', 'HMS_BRANCH_ID'],
    ['branch-code', 'HMS_BRANCH_CODE'],
    ['db', 'HMS_DB_PATH'],
    ['port', 'HMS_HTTP_PORT'],
    ['bind', 'HMS_HTTP_BIND'],
    ['sync-interval', 'HMS_SYNC_INTERVAL_SECONDS'],
    ['idle', 'HMS_IDLE_TIMEOUT_MINUTES'],
    ['pfx', 'HMS_TLS_PFX']
  ];

  /* Which field a problem the NODE reported belongs beside. */
  var BLAMES = [
    ['HMS_BRANCH_ID', 'branch-id-error'],
    ['HMS_HTTP_PORT', 'port-error'],
    ['HMS_SYNC_INTERVAL_SECONDS', 'sync-interval-error'],
    ['HMS_IDLE_TIMEOUT_MINUTES', 'idle-error'],
    ['HMS_SYNC_PEER_URL', 'peer-error'],
    ['HMS_TLS_PFX', 'pfx-error'],
    ['HMS_TLS_CERT_FILE', 'pfx-error']
  ];

  var ERRORS = [
    'peer-error', 'key-error', 'branch-id-error',
    'port-error', 'sync-interval-error', 'idle-error', 'pfx-error'
  ];

  function clearErrors() {
    for (var i = 0; i < ERRORS.length; i++) {
      var node = $(ERRORS[i]);
      if (node) { clear(node); show(node, false); }
    }
  }

  /*
   * A PROBLEM IS PUT BESIDE THE BOX IT IS ABOUT when it names a variable, and
   * in the summary otherwise. The node writes its problems for somebody reading
   * a terminal, so they name variables; this page's job is to translate
   * "HMS_BRANCH_ID is not set" into a red line under the branch box, without
   * losing the sentence that says where to find the value.
   */
  function blame(problems) {
    var rest = [];

    for (var i = 0; i < problems.length; i++) {
      var placed = false;

      for (var j = 0; j < BLAMES.length; j++) {
        if (problems[i].indexOf(BLAMES[j][0]) < 0) { continue; }

        var node = $(BLAMES[j][1]);

        /* Already carrying one: a second problem about the same box goes in
           the summary rather than replacing the first. */
        if (node && node.hidden) {
          node.textContent = problems[i];
          show(node, true);
          placed = true;
        }

        break;
      }

      if (!placed) { rest.push(problems[i]); }
    }

    return rest;
  }

  /* ── Talking to the node ──────────────────────────────────────────────── */

  function send(method, path, body) {
    var options = {
      method: method,
      headers: { Accept: 'application/json' },
      cache: 'no-store'
    };

    if (body) {
      options.headers['Content-Type'] = 'application/json';
      options.body = JSON.stringify(body);
    }

    return fetch(path, options).then(function (response) {
      return response.json().then(function (payload) {
        return { ok: response.ok, status: response.status, body: payload };
      }, function () {
        return { ok: false, status: response.status, body: {} };
      });
    });
  }

  /*
   * THE WHOLE FORM GOES WITH EVERY REQUEST, including the two that only need
   * part of it. The node is the only thing that knows which variable a field
   * becomes and what a valid one looks like, and sending the state it is
   * judging keeps that knowledge in one place. The alternative — the page
   * posting only what each button needs — makes the page decide, and then the
   * page and the node each hold half a rule.
   */
  function form() {
    return {
      branchId: $('branch-id').value,
      branchCode: $('branch-code').value,
      peerUrl: $('peer').value,
      key: $('key').value,
      databasePath: $('db').value,
      httpPort: $('port').value,
      httpBind: $('bind').value,
      syncIntervalSeconds: $('sync-interval').value,
      idleTimeoutMinutes: $('idle').value,
      tlsSelfSigned: $('self-signed').checked ? '1' : '',
      tlsPfxPath: $('pfx').value,
      tlsPfxPassword: $('pfx-password').value,
      username: $('username').value,
      password: $('password').value,
      envFileText: ''
    };
  }

  function busy(button, on, said) {
    button.disabled = on;
    if (on) {
      button.dataset.was = button.textContent;
      button.textContent = said;
    } else if (button.dataset.was) {
      button.textContent = button.dataset.was;
    }
  }

  /* ── What the node currently makes of itself ──────────────────────────── */

  function load() {
    return send('GET', '/setup/state').then(function (answer) {
      var state = answer.body || {};
      var values = state.values || {};

      for (var i = 0; i < FIELDS.length; i++) {
        var field = $(FIELDS[i][0]);
        var value = values[FIELDS[i][1]];
        if (field && value !== undefined && value !== null && value !== '') {
          field.value = value;
        }
      }

      /*
       * THE KEY BOX SAYS THE KEY IS ALREADY SET AND STAYS EMPTY. The node never
       * sends it back — a page that could read it could be made to read it —
       * and an empty box on save means "leave it alone", so somebody reopening
       * setup to change the port does not wipe the credential.
       */
      var secrets = state.secretsSet || [];
      if (secrets.indexOf('HMS_SYNC_KEY') >= 0) {
        $('key').placeholder = 'Already set \u2014 leave empty to keep it';
      }

      if (secrets.indexOf('HMS_TLS_PFX_PASSWORD') >= 0) {
        $('pfx-password').placeholder = 'Already set \u2014 leave empty to keep it';
      }

      var rest = blame(state.problems || []);

      if (rest.length > 0) {
        notice($('problems'), 'warn', 'This node cannot start yet: ' + rest.join(' '));
      } else {
        show($('problems'), false);
      }

      $('where-file').textContent = state.settingsFile || '';
      show($('where'), !!state.settingsFile);

      if (state.writable === false) {
        notice(
          $('save-notice'),
          'bad',
          'This node cannot write its own settings file at ' + (state.settingsFile || 'that location')
            + '. Run it as the account that owns that folder, or move the node somewhere it can write.');
      }

      if (state.overridden && state.overridden.length > 0) {
        notice(
          $('env-notice'),
          'warn',
          'These are set in this computer’s environment, so the settings file will NOT change them: '
            + state.overridden.join(', ') + '.');
      }

      lanNote();
    });
  }

  function lanNote() {
    show($('lan-note'), $('bind').value !== 'loopback' && !$('self-signed').checked);
  }

  /* ── Test the connection ──────────────────────────────────────────────── */

  /*
   * The address the cloud answered on, back into the box: redsea.hms.local
   * typed becomes http://redsea.hms.local once it has been reached, so what is
   * saved is exactly what was tested.
   */
  function useAnsweredAddress(result) {
    if (result && result.peerUrl) {
      $('peer').value = result.peerUrl;
    }
  }

  function probe() {
    var button = $('probe');

    clearErrors();
    busy(button, true, 'Testing…');
    notice($('probe-notice'), 'busy', 'Asking the cloud…');

    return send('POST', '/setup/probe', form()).then(function (answer) {
      var result = answer.body || {};
      busy(button, false);
      useAnsweredAddress(result);

      notice(
        $('probe-notice'),
        result.keyAccepted ? 'good' : (result.reached ? 'warn' : 'bad'),
        result.message || 'The cloud did not answer.');
    }, function () {
      busy(button, false);
      notice($('probe-notice'), 'bad', 'This node did not answer. Is it still running?');
    });
  }

  /* ── Fetch the branches ───────────────────────────────────────────────── */

  function branches() {
    var button = $('fetch-branches');

    busy(button, true, 'Signing in…');
    notice($('branches-notice'), 'busy', 'Reading the list of branches…');

    return send('POST', '/setup/branches', form()).then(function (answer) {
      var result = answer.body || {};
      var list = result.branches || [];
      useAnsweredAddress(result);

      busy(button, false);

      var select = clear($('branches'));
      select.appendChild(el('option', null, list.length ? 'Choose a branch…' : 'No branches'));
      select.firstChild.value = '';

      for (var i = 0; i < list.length; i++) {
        var option = el(
          'option',
          null,
          list[i].name + ' (' + list[i].code + ')' + (list[i].isActive === false ? ' — closed' : ''));

        option.value = list[i].id;
        option.dataset.code = list[i].code;
        select.appendChild(option);
      }

      show($('branch-pick'), list.length > 0);

      if (list.length > 0) {
        /*
         * THE PASSWORD IS DROPPED THE MOMENT IT HAS DONE ITS WORK. It bought
         * one list; keeping it in a field on a screen somebody may walk away
         * from buys nothing.
         */
        $('password').value = '';

        notice(
          $('branches-notice'),
          'good',
          list.length === 1
            ? 'One branch. Pick it below to fill in the identifier.'
            : list.length + ' branches. Pick this machine’s below.');
      } else {
        notice($('branches-notice'), result.reached ? 'warn' : 'bad',
          result.message || 'The cloud sent no branches.');
      }
    }, function () {
      busy(button, false);
      notice($('branches-notice'), 'bad', 'This node did not answer. Is it still running?');
    });
  }

  function pick() {
    var select = $('branches');
    var option = select.options[select.selectedIndex];

    if (!option || !option.value) { return; }

    $('branch-id').value = option.value;

    if (option.dataset.code) { $('branch-code').value = option.dataset.code; }

    clearErrors();
  }

  /* ── A loaded settings file ───────────────────────────────────────────── */

  /*
   * PARSED IN THE BROWSER TO FILL THE BOXES, AND AGAIN BY THE NODE TO SAVE.
   *
   * Not a duplicated rule: the node's copy is the one that decides, and it
   * accepts only keys it knows. This copy exists so the person SEES what the
   * file is about to do before anything is written — which is the entire reason
   * the file is loaded into a form rather than copied over the settings.
   */
  function applyEnv() {
    var text = $('env-text').value;

    if (!text.trim()) {
      notice($('env-notice'), 'warn', 'Choose a file or paste one first.');
      return;
    }

    var lines = text.split('\n');
    var found = 0;
    var ignored = [];

    for (var i = 0; i < lines.length; i++) {
      var line = lines[i].trim();

      if (!line || line.charAt(0) === '#') { continue; }

      var at = line.indexOf('=');
      if (at <= 0) { continue; }

      var key = line.slice(0, at).trim();
      var value = line.slice(at + 1).trim();

      if (value.length >= 2
        && ((value.charAt(0) === '"' && value.charAt(value.length - 1) === '"')
          || (value.charAt(0) === '\'' && value.charAt(value.length - 1) === '\''))) {
        value = value.slice(1, -1);
      }

      var placed = false;

      for (var j = 0; j < FIELDS.length; j++) {
        if (FIELDS[j][1] === key) {
          $(FIELDS[j][0]).value = value;
          found++;
          placed = true;
          break;
        }
      }

      if (!placed && key === 'HMS_SYNC_KEY') {
        $('key').value = value;
        found++;
        placed = true;
      }

      if (!placed && key === 'HMS_TLS_PFX_PASSWORD') {
        $('pfx-password').value = value;
        found++;
        placed = true;
      }

      if (!placed && key === 'HMS_TLS_SELF_SIGNED') {
        $('self-signed').checked = value === '1' || value === 'true';
        found++;
        placed = true;
      }

      if (!placed && key.indexOf('HMS_') === 0) { ignored.push(key); }
    }

    clearErrors();
    lanNote();

    if (found === 0) {
      notice($('env-notice'), 'warn',
        'Nothing in that file matched a setting on this screen. Is it the hospital node’s settings file?');
      return;
    }

    notice(
      $('env-notice'),
      'good',
      'Filled in ' + found + ' setting' + (found === 1 ? '' : 's') + ' from that file. Check them, then save.'
        + (ignored.length
          ? ' Kept as they are, because this screen does not set them: ' + ignored.join(', ') + '.'
          : ''));
  }

  function readFile(file) {
    var reader = new FileReader();

    reader.onload = function () {
      $('env-text').value = String(reader.result || '');
      applyEnv();
    };

    reader.onerror = function () {
      notice($('env-notice'), 'bad', 'That file could not be read from this computer.');
    };

    reader.readAsText(file);
  }

  /* ── Save ─────────────────────────────────────────────────────────────── */

  function save() {
    var button = $('save');

    clearErrors();
    busy(button, true, 'Saving…');

    var payload = form();

    /*
     * THE PASTED FILE GOES WITH IT, so a person who loaded a file and did not
     * press "fill the boxes" still gets what the file said — the node applies
     * it first and lets the boxes win over it.
     */
    payload.envFileText = $('env-text').value;

    return send('POST', '/setup/save', payload).then(function (answer) {
      var result = answer.body || {};

      busy(button, false);

      var rest = blame(result.problems || []);

      if (!result.written) {
        notice(
          $('save-notice'),
          'bad',
          (result.message || 'Nothing was saved.')
            + (rest.length ? ' ' + rest.join(' ') : ''));
        return;
      }

      if (result.configured) {
        notice(
          $('save-notice'),
          'good',
          'Saved to ' + result.path + '. Restart the node — close this window and start it again — '
            + 'and this address becomes the hospital’s console.');

        $('save').textContent = 'Saved';
        $('save').disabled = true;
        $('key').value = '';
        return;
      }

      notice(
        $('save-notice'),
        'warn',
        'Saved to ' + result.path + ', but the node still cannot start. '
          + rest.join(' '));
    }, function () {
      busy(button, false);
      notice($('save-notice'), 'bad', 'This node did not answer. Is it still running?');
    });
  }

  /* ── Wiring ───────────────────────────────────────────────────────────── */

  $('setup-form').addEventListener('submit', function (event) {
    event.preventDefault();
    save();
  });

  $('probe').addEventListener('click', probe);
  $('fetch-branches').addEventListener('click', branches);
  $('apply-env').addEventListener('click', applyEnv);
  $('branches').addEventListener('change', pick);
  $('bind').addEventListener('change', lanNote);
  $('self-signed').addEventListener('change', lanNote);

  $('env-file').addEventListener('change', function (event) {
    var file = event.target.files && event.target.files[0];
    if (file) { readFile(file); }
  });

  load();
}());
