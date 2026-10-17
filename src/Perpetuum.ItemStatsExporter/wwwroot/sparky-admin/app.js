(() => {
  'use strict';

  const tokenKey = 'sparky-admin-token';
  const state = {
    token: sessionStorage.getItem(tokenKey),
    storageAvailable: false,
    selectedTrace: null,
    traces: [],
    profiles: [],
    profileDetails: null,
    bundles: [],
    glossary: [],
    evaluations: [],
    selectedEvaluationIds: new Set(),
    knowledge: {
      response: null,
      selectedRecord: null,
      loadedRevisionId: null,
      originalOverlays: [],
      overlays: [],
      dirty: false,
      editable: false,
      offset: 0
    }
  };
  const $ = (id) => document.getElementById(id);
  const dialog = $('token-dialog');

  function setMessage(message, error = false, target = 'message') {
    const element = $(target);
    element.textContent = message;
    element.classList.toggle('error', error);
  }

  async function api(path, { method = 'GET', body, contentType = 'application/json' } = {}) {
    const headers = { Authorization: `Bearer ${state.token}`, Accept: 'application/json' };
    if (body !== undefined && contentType) headers['Content-Type'] = contentType;
    const response = await fetch(path, {
      method,
      headers,
      body,
      cache: 'no-store'
    });
    if (response.status === 401) {
      logout('The token was rejected. Enter the admin token again.');
      throw new Error('unauthorized');
    }
    const payload = response.status === 204 ? null : await response.json().catch(() => null);
    if (!response.ok) {
      const code = payload?.error || `Request failed (${response.status}).`;
      throw new Error(code);
    }
    return payload;
  }

  function logout(message = '') {
    sessionStorage.removeItem(tokenKey);
    state.token = null;
    state.storageAvailable = false;
    state.selectedTrace = null;
    state.traces = [];
    state.profiles = [];
    state.profileDetails = null;
    state.bundles = [];
    state.evaluations = [];
    state.selectedEvaluationIds.clear();
    state.knowledge = { response: null, selectedRecord: null, loadedRevisionId: null, originalOverlays: [], overlays: [], dirty: false, editable: false, offset: 0 };
    $('connection-state').textContent = 'Disconnected';
    $('connection-state').classList.remove('connected');
    $('logout').hidden = true;
    $('export-trace').disabled = true;
    $('trace-list').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Connect to Sparky to inspect request history.' }));
    $('trace-detail').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Select a trace to inspect its timeline.' }));
    $('capture-indicator').hidden = true;
    $('review-tools').hidden = true;
    $('evaluation-turn-list').replaceChildren();
    $('evaluation-note').value = '';
    $('evaluation-context-status').textContent = '';
    $('tunnel-list').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Connect to Sparky to see tunnel status.' }));
    $('evaluation-list').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Load reviewed cases for the selected profile.' }));
    $('live-knowledge-status').textContent = 'Live season data status will appear here.';
    $('knowledge-live-status').textContent = 'Live snapshot metadata will appear here. These facts are read-only and originate from the game runtime.';
    $('live-knowledge-fixture').value = '';
    $('live-knowledge-fixture').disabled = false;
    $('replay-results').replaceChildren();
    $('bundle-list').replaceChildren();
    $('revision-select').replaceChildren();
    $('replay-draft-revision').replaceChildren();
    $('profile-bundle').replaceChildren();
    $('profile-route-aliases').value = '[]';
    $('knowledge-revision').replaceChildren();
    $('knowledge-language').replaceChildren();
    $('knowledge-record-list').replaceChildren();
    $('knowledge-record-detail').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Connect to browse the knowledge bundle.' }));
    $('knowledge-overlay-list').replaceChildren();
    $('knowledge-overlay-preview').textContent = '';
    $('knowledge-context').textContent = 'Choose a profile revision to inspect its knowledge.';
    $('knowledge-edit-status').textContent = 'Overlays are read-only for Live and historical revisions.';
    $('knowledge-overlay-result').textContent = '';
    $('save-knowledge-overlays').disabled = true;
    $('profile-persona').value = '';
    $('profile-model-id').value = '';
    $('profile-history-turns').value = '';
    $('profile-history-characters').value = '';
    $('profile-answer-temperature').value = '';
    $('profile-answer-top-p').value = '';
    $('profile-summary').textContent = 'Connect to Sparky to inspect Dev and Live profiles.';
    $('profile-operation-result').textContent = '';
    $('review-result').textContent = '';
    $('feedback-note').value = '';
    $('capture-indicator').hidden = true;
    for (const id of ['service-status', 'model-status', 'bundle-status', 'storage-status', 'dev-capture', 'live-capture']) $(id).textContent = '—';
    if (message) setMessage(message, true);
    if (!dialog.open) dialog.showModal();
  }

  async function refreshStatus() {
    try {
      const [health, tunnels, glossary] = await Promise.all([
        api('/admin/api/health'), api('/admin/api/tunnels'), api('/admin/api/glossary')
      ]);
      renderGlossary(glossary);
      $('service-status').textContent = health.status;
      $('model-status').textContent = health.modelId;
      $('bundle-status').textContent = health.bundleVersion;
      $('storage-status').textContent = health.traceStoreAvailable ? 'Available' : 'Unavailable';
      state.storageAvailable = health.traceStoreAvailable;
      $('dev-capture').textContent = health.traceContentCapture.dev ? 'Enabled' : 'Metadata only';
      $('live-capture').textContent = health.traceContentCapture.live ? 'Enabled' : 'Metadata only';
      $('tunnel-list').replaceChildren(...tunnels.map(tunnel => {
        const item = document.createElement('div');
        item.className = 'tunnel-item';
        const name = document.createElement('strong');
        name.textContent = tunnel.name;
        const status = document.createElement('span');
        status.className = `state ${tunnel.state}`;
        status.textContent = tunnel.enabled ? tunnel.state : 'disabled';
        item.append(name, status);
        return item;
      }));
      $('connection-state').textContent = 'Connected';
      $('connection-state').classList.add('connected');
      $('logout').hidden = false;
      setMessage('Status refreshed.');
      await loadProfiles();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true);
    }
  }

  function makeQuery() {
    const query = new URLSearchParams();
    query.set('environment', $('environment').value);
    query.set('limit', $('limit').value);
    for (const [key, id] of [['fromUtc', 'from-utc'], ['toUtc', 'to-utc']]) {
      const value = $(id).value;
      if (value) query.set(key, new Date(value).toISOString());
    }
    for (const [key, id] of [['source', 'source'], ['status', 'status-filter'], ['label', 'label-filter']]) {
      const value = $(id).value.trim();
      if (value) query.set(key, value);
    }
    return query;
  }

  function renderTraces(traces) {
    state.traces = traces;
    const list = $('trace-list');
    if (!traces.length) {
      list.replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'No traces matched these filters.' }));
      return;
    }
    list.replaceChildren(...traces.map(trace => {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'trace-row';
      button.dataset.requestId = trace.requestId;
      const title = document.createElement('strong');
      title.textContent = trace.question || `${trace.source || 'Request'} · ${trace.outcome || 'pending'}`;
      const metadata = document.createElement('small');
      metadata.textContent = `${trace.environment} · ${trace.source || 'unknown'} · ${trace.outcome || 'unknown'} · ${new Date(trace.firstRecordedAtUtc).toLocaleString()}`;
      button.append(title, metadata);
      if (trace.labels?.length) {
        const label = document.createElement('small');
        label.textContent = `Feedback: ${trace.labels.join(', ')}`;
        button.append(label);
      }
      button.addEventListener('click', () => loadTrace(trace.requestId, trace.environment, button));
      return button;
    }));
  }

  async function loadTraces() {
    try {
      const traces = await api(`/admin/api/traces?${makeQuery()}`);
      renderTraces(traces);
      setMessage(`Loaded ${traces.length} trace${traces.length === 1 ? '' : 's'}.`);
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true);
    }
  }

  function appendText(parent, label, value) {
    if (value == null || value === '') return;
    const block = document.createElement('div');
    block.className = 'event-body';
    const heading = document.createElement('strong');
    heading.textContent = `${label}: `;
    const content = document.createElement('span');
    content.textContent = value;
    block.append(heading, content);
    parent.append(block);
  }

  function glossaryEntry(category, term) {
    return state.glossary.find(entry => entry.category === category && entry.term === term);
  }

  function updateChoiceHelp(select, category, term = select.value) {
    const label = select.closest('label');
    if (!label) return;
    let help = label.querySelector(':scope > .choice-help');
    if (!help) {
      help = document.createElement('small');
      help.className = 'choice-help';
      help.setAttribute('aria-live', 'polite');
      label.append(help);
    }
    const entry = glossaryEntry(category, term);
    help.textContent = !term || !entry
      ? `Choose a ${category.toLowerCase()} option. Search Choice explanations for definitions and examples.`
      : `${entry.meaning} ${entry.whenToUse} Example: ${entry.example}`;
  }

  function wireChoiceHelp(id, category, termSelector = control => control.value) {
    const control = $(id);
    if (!control) return;
    const update = () => updateChoiceHelp(control, category, termSelector(control));
    if (control.dataset.choiceHelpWired !== 'true') {
      control.addEventListener('change', update);
      control.dataset.choiceHelpWired = 'true';
    }
    update();
  }

  function renderGlossary(entries) {
    state.glossary = Array.isArray(entries) ? entries : [];
    const query = $('glossary-search').value.trim().toLocaleLowerCase();
    const matches = state.glossary.filter(entry => !query ||
      [entry.category, entry.term, entry.meaning, entry.whenToUse, entry.example]
        .some(value => (value ?? '').toLocaleLowerCase().includes(query)));
    const groups = new Map();
    for (const entry of matches) {
      if (!groups.has(entry.category)) groups.set(entry.category, []);
      groups.get(entry.category).push(entry);
    }
    const container = $('glossary-entries');
    container.replaceChildren();
    for (const [category, items] of groups) {
      const group = document.createElement('details');
      group.className = 'glossary-group';
      group.open = query.length > 0;
      const heading = document.createElement('summary');
      heading.textContent = `${category} (${items.length})`;
      group.append(heading);
      for (const entry of items) {
        const card = document.createElement('article');
        card.className = 'glossary-entry';
        const term = document.createElement('h4');
        term.textContent = entry.term;
        const meaning = document.createElement('p');
        meaning.textContent = entry.meaning;
        const when = document.createElement('p');
        when.textContent = `When to use: ${entry.whenToUse}`;
        const example = document.createElement('p');
        example.textContent = `Example: ${entry.example}`;
        card.append(term, meaning, when, example);
        group.append(card);
      }
      container.append(group);
    }
    $('glossary-status').textContent = state.glossary.length
      ? `Showing ${matches.length} of ${state.glossary.length} explanations. Select an option to see its meaning beside the control.`
      : 'The operator glossary could not be loaded.';
    wireChoiceHelp('profile-select', 'Profile');
    wireChoiceHelp('environment', 'Trace filter');
    wireChoiceHelp('source', 'Trace source');
    wireChoiceHelp('feedback-label', 'Feedback label');
    wireChoiceHelp('profile-capture', 'Profile option', control => control.selectedOptions[0]?.textContent ?? '');
    wireChoiceHelp('label-filter', 'Feedback label', control => control.value || '');
    wireChoiceHelp('profile-source-categories', 'Source category', control =>
      Array.from(control.selectedOptions, option => option.value).join(', '));
  }

  async function loadGlossary() {
    renderGlossary(await api('/admin/api/glossary'));
  }

  const decisionPathStages = Object.freeze({
    ingress: 'Request intake',
    interpretation: 'Route selected',
    retrieval: 'Knowledge lookup',
    answer: 'Answer generated',
    delivery: 'Response delivered'
  });
  const decisionPathExplanations = Object.freeze({
    request_received: 'The platform adapter recorded the incoming request. This does not confirm that it entered the processing queue.',
    request_queued: 'The source adapter accepted the request into Sparky’s processing queue.',
    request_rejected: 'The source adapter rejected the request before it entered the processing queue.',
    request_dropped: 'The request was dropped rather than retained for processing, usually because of a queue or capacity limit.',
    request_status_unknown: 'An ingress event exists, but its outcome does not establish whether the request was queued.',
    request_not_observed: 'No ingress or queue event was recorded for this trace.',
    model_interpreted_request: 'The configured language model selected the request route.',
    fallback_interpreted_request: 'A deterministic fallback selected the request route.',
    configured_alias_overrode_route: 'A configured literal route alias selected the effective route.',
    context_resolved_follow_up: 'Conversation context was used to interpret this follow-up.',
    scope_policy_adjusted_route: 'A fixed scope policy adjusted the interpreted scope.',
    route_decision_not_recorded: 'The trace does not record which rule selected the route.',
    knowledge_sources_selected: 'The retrieval stage selected the listed local knowledge sources.',
    resolver_found_requested_data: 'A structured resolver found the requested record.',
    resolver_did_not_find_entity: 'The selected resolver ran but found no matching record.',
    resolver_found_multiple_candidates: 'The resolver found multiple candidates and needs clarification.',
    unsupported_npc_item_family_ranking: 'This request asks for an NPC ranking over an item family; that lookup is not implemented.',
    retrieval_found_no_supporting_evidence: 'No retrieved evidence supports an answer to this request.',
    resolver_unavailable: 'The local resolver or data source was unavailable.',
    resolver_not_needed: 'This route did not require a structured lookup.',
    retrieval_completed_without_diagnostics: 'Retrieval completed, but the trace contains no detailed resolver diagnosis.',
    interpretation_not_reached: 'The request did not reach interpretation.',
    retrieval_not_reached: 'The request did not reach retrieval or structured lookup.',
    answer_generation_completed: 'Sparky produced an answer.',
    answer_generation_failed_before_delivery: 'Answer generation failed before a response could be delivered.',
    answer_generation_not_reached: 'No answer-generation event was recorded.',
    response_delivered_to_source: 'The response was delivered on the originating platform.',
    response_delivery_failed: 'Answer generation completed, but delivery failed.',
    delivery_stage_not_recorded: 'The trace contains no delivery event; this does not establish whether delivery succeeded.',
    route_decision_unavailable: 'The trace contains no recognized route decision code.'
  });

  function renderDecisionPath(path) {
    const section = $('decision-path-section');
    const list = $('decision-path-list');
    const message = $('decision-path-message');
    const glossary = $('decision-path-glossary');
    list.replaceChildren();
    glossary.replaceChildren();
    section.hidden = false;
    const inspectRevisionButton = $('inspect-knowledge-from-trace');
    inspectRevisionButton.hidden = !(state.selectedTrace?.trace?.events ?? []).some(event => event.configRevision);
    if (!path?.nodes?.length) {
      message.textContent = 'No decision path is available for this trace.';
      return;
    }
    message.textContent = path.contentAvailable
      ? 'Stages show the route, lookup result, answer generation, and delivery recorded for this request.'
      : 'Question-derived text is unavailable or expired. The path shows metadata-only diagnostics.';
    for (const node of path.nodes) {
      const item = document.createElement('li');
      const status = ['recognized', 'rejected', 'queued', 'dropped', 'accepted', 'unauthorized', 'invalid_request', 'busy', 'answered', 'not_found', 'unsupported', 'cancelled', 'timeout', 'unavailable', 'returned', 'sent', 'failed', 'completed', 'trace_gap', 'unknown', 'not_run', 'not_observed'].includes(node.status)
        ? node.status
        : 'unknown';
      item.className = `decision-path-node status-${status}`;
      const title = document.createElement('div');
      title.className = 'decision-path-node-heading';
      const stage = document.createElement('strong');
      stage.textContent = decisionPathStages[node.stage] ?? 'Processing stage';
      const state = document.createElement('span');
      state.className = 'decision-path-status';
      state.textContent = status.replaceAll('_', ' ');
      title.append(stage, state);
      const explanation = document.createElement('p');
      explanation.textContent = decisionPathExplanations[node.summaryCode] ?? 'No explanation is available for this recorded stage.';
      item.append(title, explanation);
      if (node.decisionCode) {
        const code = document.createElement('button');
        code.type = 'button';
        code.className = 'inline-link decision-path-code';
        code.textContent = `Decision: ${node.decisionCode.replaceAll('_', ' ')}`;
        code.title = 'Open this decision code in the operator glossary';
        code.addEventListener('click', () => openGlossarySearch(node.decisionCode));
        item.append(code);
      }
      if (node.stage === 'interpretation') {
        const route = document.createElement('p');
        route.className = 'decision-path-facts';
        const parsed = node.parsedIntent || 'not recorded';
        const effective = node.effectiveIntent || parsed;
        route.textContent = `Parsed route: ${parsed} · Effective route: ${effective}${node.focus ? ` · Focus: ${node.focus}` : ''}`;
        item.append(route);
      }
      if (node.resolverOperation || node.resolverOutcome) {
        const resolver = document.createElement('p');
        resolver.className = 'decision-path-facts';
        resolver.textContent = `Resolver: ${node.resolverOperation || 'unspecified'} · Outcome: ${node.resolverOutcome || 'not recorded'}`;
        item.append(resolver);
      }
      if (node.query) {
        const query = document.createElement('p');
        query.className = 'decision-path-facts';
        query.textContent = `Lookup query: ${node.query}`;
        item.append(query);
      }
      if (node.candidates?.length) {
        const candidates = document.createElement('p');
        candidates.className = 'decision-path-facts';
        candidates.textContent = `Entity candidates: ${node.candidates.join(', ')}`;
        item.append(candidates);
      }
      if (node.selectedSourceIds?.length) {
        const sources = document.createElement('p');
        sources.className = 'decision-path-sources';
        sources.append(document.createTextNode('Knowledge sources: '));
        node.selectedSourceIds.forEach((sourceId, index) => {
          if (index) sources.append(document.createTextNode(', '));
          const source = document.createElement('button');
          source.type = 'button';
          source.className = 'inline-link';
          source.textContent = sourceId;
          source.addEventListener('click', () => openKnowledgeFromTrace(sourceId));
          sources.append(source);
        });
        item.append(sources);
      }
      if (node.references?.length) {
        const references = document.createElement('div');
        references.className = 'decision-path-sources';
        const label = document.createElement('span');
        label.textContent = 'Resolved references: ';
        references.append(label);
        node.references.forEach((reference, index) => {
          if (index) references.append(document.createTextNode(', '));
          const button = document.createElement('button');
          button.type = 'button';
          button.className = 'inline-link';
          button.textContent = reference.displayName ? `${reference.displayName} (${reference.canonicalName})` : reference.canonicalName;
          button.addEventListener('click', () => openKnowledgeFromTrace(reference.canonicalName));
          references.append(button);
        });
        item.append(references);
      }
      list.append(item);
    }
    const explanation = document.createElement('details');
    explanation.className = 'path-reading-help';
    const summary = document.createElement('summary');
    summary.textContent = 'How to read these decisions';
    const description = document.createElement('p');
    description.textContent = 'The route stage shows the selected intent; the lookup stage distinguishes a missing record from an unsupported operation; source links open the exact bundle revision recorded by this request. These are recorded decisions, not hidden model reasoning.';
    explanation.append(summary, description);
    for (const [category, term] of [['Intent', 'StructuredItem'], ['Resolver outcome', 'not_found'], ['Knowledge source', 'Generated bundle']]) {
      const entry = glossaryEntry(category, term);
      if (!entry) continue;
      const card = document.createElement('p');
      card.textContent = `${term}: ${entry.meaning} Example: ${entry.example}`;
      explanation.append(card);
    }
    const glossaryLink = document.createElement('button');
    glossaryLink.type = 'button';
    glossaryLink.className = 'quiet-button';
    glossaryLink.textContent = 'Open choice explanations';
    glossaryLink.addEventListener('click', () => openGlossarySearch('resolver outcome'));
    explanation.append(glossaryLink);
    glossary.append(explanation);
  }

  function openGlossarySearch(query) {
    $('glossary-search').value = query;
    renderGlossary(state.glossary);
    $('glossary-panel').scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  async function loadTrace(requestId, environment, button) {
    try {
      const result = await api(`/admin/api/traces/${encodeURIComponent(requestId)}?environment=${encodeURIComponent(environment)}`);
      state.selectedTrace = { requestId, environment, ...result };
      const evaluationPrefill = capturedEvaluationQuestions(result.trace.events);
      resetEvaluationTurns(evaluationPrefill.questions);
      $('evaluation-context-status').textContent = evaluationPrefill.usedHistory
        ? `Prefilled ${evaluationPrefill.questions.length} player turns from captured conversation history, including the selected question.`
        : evaluationPrefill.questions.length
          ? 'Only the selected question was captured for this trace; prior conversation turns were unavailable.'
          : 'Question content was not captured, so the evaluation sequence starts empty.';
      $('export-trace').disabled = false;
      $('review-tools').hidden = false;
      document.querySelectorAll('.trace-row').forEach(row => row.classList.toggle('selected', row === button));
      const detail = $('trace-detail');
      detail.replaceChildren();
      const header = document.createElement('h3');
      header.textContent = `Request ${result.trace.requestId}`;
      detail.append(header);
      renderDecisionPath(result.decisionPath);
      if (!result.trace.events.some(event => event.question || event.answer)) {
        $('capture-indicator').hidden = false;
        $('capture-indicator').textContent = 'Question and answer content were not captured for this trace. Metadata is available.';
      } else {
        $('capture-indicator').hidden = true;
      }
      for (const event of result.trace.events) {
        const card = document.createElement('article');
        card.className = 'timeline-event';
        const headingRow = document.createElement('div');
        headingRow.className = 'event-heading';
        const stage = document.createElement('span');
        stage.textContent = `${event.source} · ${event.stage} · ${event.outcome}`;
        const time = document.createElement('time');
        time.textContent = new Date(event.recordedAtUtc).toLocaleTimeString();
        headingRow.append(stage, time);
        card.append(headingRow);
        appendText(card, 'Question', event.question);
        appendText(card, 'Answer', event.answer);
        appendText(card, 'Query', event.searchQuery);
        appendText(card, 'Parsed route', [event.intent, event.focus].filter(Boolean).join(' · '));
        appendText(card, 'Effective route', [event.effectiveIntent, event.effectiveFocus].filter(Boolean).join(' · '));
        appendText(card, 'Resolver', [event.resolverCategory, event.resolverOutcome].filter(Boolean).join(' · '));
        appendText(card, 'Context used', event.contextMessageCount == null && event.contextCharacterCount == null
          ? null
          : `${event.contextMessageCount ?? 0}/${event.conversationHistoryTurns ?? '?'} messages · ${event.contextCharacterCount ?? 0}/${event.conversationHistoryCharacters ?? '?'} characters`);
        appendText(card, 'Context flags', [
          event.hasContextSummary ? 'summary' : null,
          event.hasPendingClarification ? 'pending clarification' : null,
          event.contextBudgetTrimmed ? 'trimmed to budget' : null
        ].filter(Boolean).join(' · '));
        appendText(card, 'Comparison route', [event.comparisonSubjectCount == null ? null : `${event.comparisonSubjectCount} subjects`, event.comparisonAttributeCategory, event.comparisonResultCategory].filter(Boolean).join(' · '));
        appendText(card, 'Selected sources', event.selectedSourceIds?.join(', '));
        if (event.selectedEvidence?.length) {
          appendText(card, 'Selected passage evidence', event.selectedEvidence.map(item =>
            `[${item.sourceId} · language ${item.languageId ?? 'neutral'} · ${item.authority}]\n${item.text}`
          ).join('\n\n'));
        }
        const liveKnowledge = [
          event.liveKnowledgeProvider,
          event.liveKnowledgeSchemaVersion ? `schema ${event.liveKnowledgeSchemaVersion}` : null,
          event.liveKnowledgeFreshness,
          Number.isFinite(event.liveKnowledgeCaptureAgeMinutes) ? `age ${event.liveKnowledgeCaptureAgeMinutes.toFixed(1)} min` : null,
          event.liveKnowledgeHash ? `hash ${event.liveKnowledgeHash}` : null
        ].filter(Boolean).join(' · ');
        appendText(card, 'Live knowledge', liveKnowledge);
        if (event.contextTurns?.length) {
          appendText(card, 'Context turns', event.contextTurns.map(turn => `${turn.role}: ${turn.content}`).join('\n'));
        }
        appendText(card, 'Context summary', event.contextSummary);
        if (event.pendingClarification) {
          appendText(card, 'Pending clarification', [
            event.pendingClarification.originalQuestion,
            event.pendingClarification.candidateNames?.join(', ')
          ].filter(Boolean).join(' · '));
        }
        if (event.comparisonDiagnostics) {
          const diagnostics = event.comparisonDiagnostics;
          appendText(card, 'Comparison subjects', diagnostics.subjects?.map(subject => `${subject.displayName} (${subject.referenceSource})`).join(' vs '));
          appendText(card, 'Comparison metric', diagnostics.metricPhrase);
          appendText(card, 'Comparison outcome', diagnostics.resultCategory);
          if (diagnostics.facts?.length) {
            appendText(card, 'Verified comparison facts', diagnostics.facts.map(fact => {
              const values = (fact.values ?? []).join(' vs ');
              const unit = fact.unit ? ` ${fact.unit}` : '';
              const difference = fact.difference == null ? '' : ` · difference ${fact.difference}${unit}`;
              const leader = fact.leadingSubjectName ? ` · directional leader: ${fact.leadingSubjectName}` : '';
              return `${fact.attributeLabel}: ${values}${unit}${difference}${leader}`;
            }).join('\n'));
          }
        }
        appendText(card, 'Model', event.modelId);
        appendText(card, 'Profile revision', event.configRevision);
        appendText(card, 'Knowledge bundle', event.bundleVersion);
        if (event.answerTemperature != null || event.answerTopP != null) {
          appendText(card, 'Answer tuning', `temperature ${event.answerTemperature} · top-p ${event.answerTopP} · history ${event.conversationHistoryTurns}/${event.conversationHistoryCharacters}`);
        }
        appendText(card, 'Revision', event.configRevision);
        appendText(card, 'Bundle', event.bundleVersion);
        appendText(card, 'Elapsed', event.elapsedMilliseconds == null ? null : `${event.elapsedMilliseconds} ms`);
        detail.append(card);
      }
      $('export-trace').disabled = false;
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true);
    }
  }

  async function exportTrace() {
    if (!state.selectedTrace || !state.token) return;
    const { requestId, environment } = state.selectedTrace;
    const includeContent = $('export-content').checked;
    const url = `/admin/api/traces/${encodeURIComponent(requestId)}/export?environment=${encodeURIComponent(environment)}&includeContent=${includeContent}`;
    try {
      const response = await fetch(url, { headers: { Authorization: `Bearer ${state.token}`, Accept: 'application/json' }, cache: 'no-store' });
      if (response.status === 401) {
        logout('The token was rejected. Enter the admin token again.');
        return;
      }
      if (!response.ok) throw new Error(`Export failed (${response.status}).`);
      const blob = await response.blob();
      const objectUrl = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = objectUrl;
      link.download = `sparky-trace-${requestId}.json`;
      link.click();
      URL.revokeObjectURL(objectUrl);
      setMessage('Sanitized trace export downloaded.');
    } catch (error) {
      setMessage(error.message, true);
    }
  }

  function selectedProfile() { return $('profile-select').value; }

  function profileConfigurationOverlays(details) {
    const configuration = details?.draftConfiguration ?? details?.activeConfiguration;
    return structuredClone(configuration?.knowledgeOverlays ?? []);
  }

  function knowledgeOverlayDraftConfiguration(details, revisionId, overlays) {
    let base = null;
    if (revisionId && revisionId === details?.draftRevisionId) base = details.draftConfiguration;
    else if (!details?.draftRevisionId && revisionId && revisionId === details?.summary?.activeRevisionId)
      base = details.activeConfiguration;
    if (!base) throw new Error('Select the current Dev draft, or the active revision when no draft exists.');
    return { ...structuredClone(base), knowledgeOverlays: structuredClone(overlays ?? []) };
  }

  function profileRequest() {
    return {
      schemaVersion: 3,
      modelId: $('profile-model-id').value.trim(),
      maxAnswerCharacters: Number($('profile-answer-limit').value),
      maxCompletionTokens: Number($('profile-token-limit').value),
      inferenceTimeoutSeconds: Number($('profile-timeout').value),
      maxConcurrentRequests: Number($('profile-concurrency').value),
      conversationHistoryTurns: Number($('profile-history-turns').value),
      conversationHistoryCharacters: Number($('profile-history-characters').value),
      liveKnowledge: { currentSnapshotMaxAgeMinutes: Number($('profile-live-snapshot-age').value) },
      answerTemperature: Number($('profile-answer-temperature').value),
      answerTopP: Number($('profile-answer-top-p').value),
      captureContent: $('profile-capture').value === 'true',
      contentRetentionDays: Number($('profile-content-retention').value),
      metadataRetentionDays: Number($('profile-metadata-retention').value),
      personaStyle: $('profile-persona').value,
      retrieval: {
        maxPassages: Number($('profile-max-passages').value),
        maxCharacters: Number($('profile-max-retrieval-chars').value),
        minimumScore: Number($('profile-min-score').value),
        sourceCategories: Array.from($('profile-source-categories').selectedOptions, option => option.value)
      },
      routeAliases: JSON.parse($('profile-route-aliases').value),
      bundleVersion: $('profile-bundle').value,
      knowledgeOverlays: profileConfigurationOverlays(state.profileDetails)
    };
  }

  function fillProfile(configuration) {
    if (!configuration) return;
    $('profile-model-id').value = configuration.modelId ?? '';
    $('profile-answer-limit').value = configuration.maxAnswerCharacters ?? '';
    $('profile-token-limit').value = configuration.maxCompletionTokens ?? '';
    $('profile-timeout').value = configuration.inferenceTimeoutSeconds ?? '';
    $('profile-concurrency').value = configuration.maxConcurrentRequests ?? '';
    $('profile-history-turns').value = configuration.conversationHistoryTurns ?? 8;
    $('profile-history-characters').value = configuration.conversationHistoryCharacters ?? 4000;
    $('profile-live-snapshot-age').value = configuration.liveKnowledge?.currentSnapshotMaxAgeMinutes ?? 15;
    $('profile-answer-temperature').value = configuration.answerTemperature ?? 0.2;
    $('profile-answer-top-p').value = configuration.answerTopP ?? 0.9;
    $('profile-capture').value = String(configuration.captureContent ?? false);
    $('profile-content-retention').value = configuration.contentRetentionDays ?? '';
    $('profile-metadata-retention').value = configuration.metadataRetentionDays ?? '';
    $('profile-max-passages').value = configuration.retrieval?.maxPassages ?? '';
    $('profile-max-retrieval-chars').value = configuration.retrieval?.maxCharacters ?? '';
    $('profile-min-score').value = configuration.retrieval?.minimumScore ?? '';
    $('profile-persona').value = configuration.personaStyle ?? '';
    $('profile-route-aliases').value = JSON.stringify(configuration.routeAliases ?? [], null, 2);
    const categories = new Set(configuration.retrieval?.sourceCategories ?? []);
    for (const option of $('profile-source-categories').options) option.selected = categories.has(option.value);
    const bundle = $('profile-bundle');
    const version = configuration.bundleVersion ?? '';
    if (version && !Array.from(bundle.options).some(option => option.value === version)) {
      bundle.add(new Option(`${version} (active)`, version));
    }
    bundle.value = version;
  }

  function renderProfile(details) {
    state.profileDetails = details;
    const summary = details.summary;
    const configuration = details.draftConfiguration ?? details.activeConfiguration;
    $('profile-summary').textContent = `${summary.profile}: ${summary.enabled ? 'enabled' : 'disabled'} · active ${summary.activeRevisionId ?? 'none'} · bundle ${summary.bundleVersion ?? 'none'}${details.draftRevisionId ? ` · draft ${details.draftRevisionId}` : ''}`;
    fillProfile(configuration);
    const describeTuning = value => value
      ? `${value.conversationHistoryTurns ?? 8} history messages / ${value.conversationHistoryCharacters ?? 4000} chars · temperature ${value.answerTemperature ?? 0.2} · top-p ${value.answerTopP ?? 0.9} · live data max age ${value.liveKnowledge?.currentSnapshotMaxAgeMinutes ?? 15} min`
      : 'not configured';
    $('profile-effective-settings').textContent = `Active settings: ${describeTuning(details.activeConfiguration)} · Draft settings: ${details.draftConfiguration ? describeTuning(details.draftConfiguration) : 'none'}`;
    const fixture = $('live-knowledge-fixture');
    fixture.disabled = summary.profile !== 'Dev';
    if (fixture.disabled) fixture.value = '';
    const revisions = $('revision-select');
    const revisionOptions = details.revisions.map(revision => {
      const option = new Option(`${revision.isActive ? 'ACTIVE' : revision.isDraft ? 'DRAFT' : 'saved'} · ${revision.revisionId} · ${new Date(revision.createdAtUtc).toLocaleString()}`, revision.revisionId);
      option.dataset.draft = String(revision.isDraft);
      return option;
    });
    revisions.replaceChildren(...revisionOptions);
    if (details.draftRevisionId) revisions.value = details.draftRevisionId;
    else if (summary.activeRevisionId) revisions.value = summary.activeRevisionId;
    const knowledgeRevision = $('knowledge-revision');
    knowledgeRevision.replaceChildren(...details.revisions.map(revision => {
      const option = new Option(`${revision.isActive ? 'ACTIVE' : revision.isDraft ? 'DRAFT' : 'saved'} · ${revision.revisionId} · ${revision.bundleVersion}`, revision.revisionId);
      option.dataset.draft = String(revision.isDraft);
      return option;
    }));
    if (details.draftRevisionId) knowledgeRevision.value = details.draftRevisionId;
    else if (summary.activeRevisionId) knowledgeRevision.value = summary.activeRevisionId;
    state.knowledge.selectedRecord = null;
    state.knowledge.loadedRevisionId = null;
    state.knowledge.originalOverlays = structuredClone(configuration?.knowledgeOverlays ?? []);
    state.knowledge.overlays = structuredClone(configuration?.knowledgeOverlays ?? []);
    state.knowledge.dirty = false;
    const replayRevisions = details.revisions.filter(revision => revision.isDraft)
      .map(revision => new Option(`${revision.revisionId} · ${new Date(revision.createdAtUtc).toLocaleString()}`, revision.revisionId));
    $('replay-draft-revision').replaceChildren(...replayRevisions);
    if (details.draftRevisionId) $('replay-draft-revision').value = details.draftRevisionId;

    const disabled = !summary.enabled || !state.storageAvailable;
    if (!state.storageAvailable)
      $('profile-summary').textContent += ' · edits unavailable until trace storage recovers';
    const liveProfile = summary.profile === 'Live';
    if (liveProfile)
      $('profile-summary').textContent += ' · read-only; change Live through explicit Dev promotion or rollback';
    for (const element of document.querySelectorAll('#profiles-panel input, #profiles-panel select, #profiles-panel textarea, #profiles-panel button')) {
      if (element.id === 'profile-select' || element.id === 'refresh-profiles') continue;
      const sharedBundleStaging = element.id === 'bundle-file' || element.id === 'stage-bundle';
      const rollbackReason = element.id === 'profile-reason';
      element.disabled = disabled || (liveProfile && !sharedBundleStaging && !rollbackReason);
    }
    $('save-draft').disabled = disabled || liveProfile;
    $('validate-draft').disabled = disabled || liveProfile;
    $('activate-draft').disabled = disabled || liveProfile || !revisionIsDraft();
    $('promote-live').disabled = disabled || summary.profile !== 'Dev' || !revisionIsAvailable();
    $('rollback-profile').disabled = disabled || details.revisions.filter(revision => revision.activatedAtUtc).length < 2;
    $('profile-reason').disabled = disabled;
    updateKnowledgeEditorState();
    updateReplayButton();
  }

  function revisionIsDraft() {
    const option = $('revision-select').selectedOptions[0];
    return option?.dataset.draft === 'true';
  }

  function revisionIsAvailable() { return Boolean($('revision-select').value); }

  async function loadBundles() {
    state.bundles = await api('/admin/api/bundles');
    const select = $('profile-bundle');
    const previous = select.value;
    select.replaceChildren(...state.bundles.map(bundle => new Option(`${bundle.version} · ${bundle.sizeBytes.toLocaleString()} bytes`, bundle.version)));
    if (previous && Array.from(select.options).some(option => option.value === previous)) select.value = previous;
    $('bundle-list').replaceChildren(...(state.bundles.length ? state.bundles.map(bundle => {
      const item = document.createElement('span');
      item.className = 'bundle-item';
      item.textContent = `${bundle.version} · ${new Date(bundle.stagedAtUtc).toLocaleString()} · ${bundle.sizeBytes.toLocaleString()} bytes`;
      return item;
    }) : [Object.assign(document.createElement('p'), { className: 'muted', textContent: 'No staged bundles loaded.' })]));
  }

  async function loadProfile() {
    const profile = selectedProfile();
    const [details] = await Promise.all([api(`/admin/api/profiles/${encodeURIComponent(profile)}`), loadBundles()]);
    renderProfile(details);
    await Promise.all([loadEvaluations(), refreshLiveKnowledgeStatus(profile), loadKnowledge()]);
  }

  function selectedKnowledgeLanguage() {
    const value = $('knowledge-language').value;
    return value === '' ? null : Number(value);
  }

  function updateKnowledgeEditorState() {
    const details = state.profileDetails;
    const profile = selectedProfile();
    const revisionId = $('knowledge-revision').value;
    const isCurrentDraft = Boolean(revisionId && revisionId === details?.draftRevisionId);
    const isActiveWithoutDraft = Boolean(revisionId && !details?.draftRevisionId && revisionId === details?.summary.activeRevisionId);
    state.knowledge.editable = profile === 'Dev' && state.storageAvailable && Boolean(isCurrentDraft || isActiveWithoutDraft);
    $('knowledge-edit-status').textContent = state.knowledge.editable
      ? isCurrentDraft
        ? 'Editing the current Dev draft. Save preserves its settings and overlays; validate and replay it before activation.'
        : 'No Dev draft exists, so the active revision can be used as the overlay starting point. Save creates a draft; validate and replay it before activation.'
      : profile === 'Live'
        ? 'Live knowledge is read-only. Edit Dev and promote its reviewed revision explicitly.'
        : !state.storageAvailable
          ? 'Editing is unavailable while profile/trace storage is unavailable.'
          : details?.draftRevisionId && revisionId === details?.summary.activeRevisionId
            ? 'A Dev draft already exists. Select that draft to edit overlays so the active snapshot cannot overwrite it.'
            : 'This is a historical revision. Switch to the current Dev draft, or to Active when no draft exists.';
    const supportedAlias = ['item', 'robot', 'robotModule', 'npc'].includes(state.knowledge.selectedRecord?.recordKind);
    for (const id of ['knowledge-alias-phrase', 'knowledge-alias-provenance', 'knowledge-passage-category', 'knowledge-passage-text', 'knowledge-passage-provenance'])
      $(id).disabled = !state.knowledge.editable;
    $('knowledge-alias-form').querySelector('button[type="submit"]').disabled = !state.knowledge.editable || !supportedAlias;
    $('knowledge-passage-form').querySelector('button[type="submit"]').disabled = !state.knowledge.editable;
    $('save-knowledge-overlays').disabled = !state.knowledge.editable || !state.knowledge.dirty;
  }

  function setKnowledgePageStatus(message, error = false) {
    $('knowledge-page-status').textContent = message;
    $('knowledge-page-status').classList.toggle('error', error);
  }

  function renderKnowledgeRecords(page) {
    const list = $('knowledge-record-list');
    list.replaceChildren();
    if (!page?.records?.length) {
      list.append(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'No knowledge records matched this search.' }));
      return;
    }
    const traceSources = new Set((state.selectedTrace?.trace?.events ?? []).flatMap(event => event.selectedSourceIds ?? []));
    const traceEntities = new Set((state.selectedTrace?.trace?.events ?? []).flatMap(event =>
      event.resolverDiagnostics?.references?.map(reference => reference.canonicalName) ?? []));
    for (const record of page.records) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'knowledge-record-button';
      if (state.knowledge.selectedRecord?.canonicalKey === record.canonicalKey &&
          state.knowledge.selectedRecord?.recordKind === record.recordKind &&
          state.knowledge.selectedRecord?.languageId === record.languageId) button.classList.add('selected');
      const name = document.createElement('strong');
      name.textContent = record.displayName || record.canonicalKey;
      const metadata = document.createElement('small');
      metadata.textContent = record.sourceId
        ? `${record.recordKind} · source ${record.sourceId}${record.languageId == null ? '' : ` · language ${record.languageId}`}`
        : `${record.recordKind} · ${record.canonicalKey}${record.languageId == null ? '' : ` · language ${record.languageId}`}`;
      const source = document.createElement('small');
      source.textContent = record.source;
      button.append(name, metadata, source);
      if (traceSources.has(record.sourceId) || traceSources.has(record.canonicalKey) || traceEntities.has(record.canonicalKey)) {
        const used = document.createElement('small');
        used.textContent = 'Used in selected trace';
        used.className = 'used-in-trace';
        button.append(used);
      }
      button.addEventListener('click', () => loadKnowledgeRecord(record));
      list.append(button);
    }
  }

  async function loadKnowledge() {
    if (!state.token) return;
    const revisionId = $('knowledge-revision').value;
    if (!revisionId) {
      $('knowledge-context').textContent = 'No profile revision is available to inspect.';
      setKnowledgePageStatus('No revision selected.');
      return;
    }
    try {
      const query = new URLSearchParams({
        environment: selectedProfile(),
        revisionId,
        kind: $('knowledge-kind').value,
        offset: String(state.knowledge.offset),
        limit: '25'
      });
      const languageId = selectedKnowledgeLanguage();
      if (languageId !== null) query.set('languageId', String(languageId));
      const text = $('knowledge-query').value.trim();
      if (text) query.set('query', text);
      const response = await api(`/admin/api/knowledge?${query}`);
      const revisionChanged = state.knowledge.loadedRevisionId !== response.revisionId;
      if (revisionChanged) {
        state.knowledge.selectedRecord = null;
        $('knowledge-record-detail').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Select a record to inspect its exact facts and source.' }));
      }
      if (state.knowledge.loadedRevisionId !== response.revisionId || !state.knowledge.dirty) {
        state.knowledge.originalOverlays = structuredClone(response.knowledgeOverlays ?? []);
        state.knowledge.overlays = structuredClone(response.knowledgeOverlays ?? []);
        state.knowledge.dirty = false;
      }
      state.knowledge.loadedRevisionId = response.revisionId;
      state.knowledge.response = response;
      const languageSelect = $('knowledge-language');
      const previousLanguage = languageSelect.value;
      const languageOptions = [new Option('All languages', '')].concat((response.supportedLanguages ?? [])
        .map(language => new Option(`${language.name} · ${language.languageId}`, String(language.languageId))));
      languageSelect.replaceChildren(...languageOptions);
      if (Array.from(languageSelect.options).some(option => option.value === previousLanguage)) languageSelect.value = previousLanguage;
      else languageSelect.value = '';
      $('knowledge-context').textContent = `${response.profile} · ${response.revisionKind} revision ${response.revisionId} · bundle ${response.bundleVersion}`;
      renderKnowledgeRecords(response.page);
      const { offset, limit, total } = response.page;
      setKnowledgePageStatus(total ? `Showing ${offset + 1}–${Math.min(offset + limit, total)} of ${total} records.` : 'No records matched this search.');
      $('knowledge-previous').disabled = offset === 0;
      $('knowledge-next').disabled = offset + limit >= total;
      if (state.knowledge.selectedRecord && !response.page.records.some(record =>
        record.recordKind === state.knowledge.selectedRecord.recordKind && record.canonicalKey === state.knowledge.selectedRecord.canonicalKey)) {
        state.knowledge.selectedRecord = null;
        $('knowledge-record-detail').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Select a record to inspect its exact facts and source.' }));
      }
      renderKnowledgeOverlays();
      updateKnowledgeEditorState();
    } catch (error) {
      $('knowledge-context').textContent = `Knowledge view unavailable (${error.message}).`;
      setKnowledgePageStatus(error.message, true);
    }
  }

  async function loadKnowledgeRecord(summary) {
    state.knowledge.selectedRecord = summary;
    const query = new URLSearchParams({ environment: selectedProfile(), revisionId: $('knowledge-revision').value });
    const languageId = summary.languageId ?? selectedKnowledgeLanguage();
    if (languageId !== null) query.set('languageId', String(languageId));
    try {
      const response = await api(`/admin/api/knowledge/${encodeURIComponent(summary.recordKind)}/${encodeURIComponent(summary.canonicalKey)}?${query}`);
      state.knowledge.selectedRecord = response.record;
      renderKnowledgeRecords(state.knowledge.response?.page);
      renderKnowledgeRecordDetail(response.record);
      if (['item', 'robot', 'robotModule', 'npc'].includes(response.record.recordKind))
        $('knowledge-alias-target').value = `${response.record.recordKind}: ${response.record.canonicalKey}`;
      else $('knowledge-alias-target').value = '';
      updateKnowledgeEditorState();
    } catch (error) {
      $('knowledge-record-detail').replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: `Record detail unavailable (${error.message}).` }));
    }
  }

  function renderKnowledgeRecordDetail(record) {
    const detail = $('knowledge-record-detail');
    detail.replaceChildren();
    const heading = document.createElement('h3');
    heading.textContent = record.displayName || record.canonicalKey;
    const canonical = document.createElement('p');
    canonical.className = 'knowledge-source';
    canonical.textContent = record.sourceId
      ? `${record.recordKind} · source ${record.sourceId}${record.languageId == null ? '' : ` · language ${record.languageId}`}`
      : `${record.recordKind} · ${record.canonicalKey}${record.languageId == null ? '' : ` · language ${record.languageId}`}`;
    const source = document.createElement('p');
    source.className = 'knowledge-source';
    source.textContent = `Source: ${record.source}. ${record.editability}`;
    detail.append(heading, canonical, source);
    for (const field of record.fields ?? []) {
      const card = document.createElement('article');
      card.className = 'knowledge-field';
      const label = document.createElement('h4');
      label.textContent = field.name;
      const list = document.createElement('ul');
      for (const value of field.values ?? []) list.append(Object.assign(document.createElement('li'), { textContent: value }));
      card.append(label, list);
      detail.append(card);
    }
    if (record.text) {
      const text = document.createElement('p');
      text.className = 'knowledge-record-text';
      text.textContent = record.text;
      detail.append(text);
    }
    if (record.provenance) {
      const provenance = document.createElement('p');
      provenance.className = 'knowledge-source';
      provenance.textContent = `Provenance: ${record.provenance}`;
      detail.append(provenance);
    }
  }

  function renderKnowledgeOverlays() {
    const list = $('knowledge-overlay-list');
    list.replaceChildren();
    const overlays = state.knowledge.overlays;
    if (!overlays.length) list.append(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'No Dev overlays in this revision.' }));
    for (const overlay of overlays) {
      const row = document.createElement('article');
      row.className = 'knowledge-overlay-row';
      const text = document.createElement('p');
      text.textContent = overlay.kind === 'entity_alias'
        ? `${overlay.phrase} → ${overlay.entityKind}:${overlay.canonicalDefinitionName} · language ${overlay.languageId} · ${overlay.provenance}`
        : `[${overlay.sourceCategory}] ${overlay.text} · language ${overlay.languageId} · ${overlay.provenance}`;
      row.append(text);
      if (state.knowledge.editable) {
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'quiet-button';
        remove.textContent = 'Remove';
        remove.addEventListener('click', () => {
          state.knowledge.overlays = state.knowledge.overlays.filter(candidate => candidate.overlayId !== overlay.overlayId);
          state.knowledge.dirty = true;
          renderKnowledgeOverlays();
          updateKnowledgeEditorState();
        });
        row.append(remove);
      }
      list.append(row);
    }
    const before = new Map(state.knowledge.originalOverlays.map(overlay => [overlay.overlayId, overlay]));
    const after = new Map(overlays.map(overlay => [overlay.overlayId, overlay]));
    const removed = [...before.keys()].filter(id => !after.has(id)).map(id => ({ change: 'removed', overlay: before.get(id) }));
    const added = [...after.keys()].filter(id => !before.has(id)).map(id => ({ change: 'added', overlay: after.get(id) }));
    const changed = [...after.keys()].filter(id => before.has(id) && JSON.stringify(before.get(id)) !== JSON.stringify(after.get(id)))
      .map(id => ({ change: 'changed', before: before.get(id), after: after.get(id) }));
    $('knowledge-overlay-preview').textContent = JSON.stringify({ added, removed, changed }, null, 2);
    $('save-knowledge-overlays').disabled = !state.knowledge.editable || !state.knowledge.dirty;
  }

  function newOverlayId(prefix) {
    const suffix = globalThis.crypto?.randomUUID?.().replaceAll('-', '') ?? `${Date.now()}${Math.random().toString(16).slice(2)}`;
    return `${prefix}-${suffix}`.slice(0, 64);
  }

  function languageForOverlay() {
    const selected = selectedKnowledgeLanguage();
    return selected ?? state.knowledge.response?.supportedLanguages?.find(language => language.languageId === 0)?.languageId ??
      state.knowledge.response?.supportedLanguages?.[0]?.languageId ?? 0;
  }

  function addKnowledgeOverlay(overlay) {
    if (!state.knowledge.editable) throw new Error('Select a current Dev active or draft revision to edit overlays.');
    if (state.knowledge.overlays.length >= 32) throw new Error('A profile can contain at most 32 overlays.');
    if (overlay.kind === 'curated_passage' && state.knowledge.overlays.filter(candidate => candidate.kind === 'curated_passage').length >= 16)
      throw new Error('A profile can contain at most 16 curated passages.');
    state.knowledge.overlays = [...state.knowledge.overlays, overlay];
    state.knowledge.dirty = true;
    renderKnowledgeOverlays();
    updateKnowledgeEditorState();
  }

  async function saveKnowledgeOverlays() {
    try {
      if (!state.knowledge.editable || selectedProfile() !== 'Dev') throw new Error('Only the current Dev revision can be edited.');
      const reason = getReason();
      if (!reason) throw new Error('Enter a change reason before saving the overlay draft.');
      const configuration = profileRequest();
      const overlayConfiguration = knowledgeOverlayDraftConfiguration(
        state.profileDetails,
        $('knowledge-revision').value,
        state.knowledge.overlays);
      configuration.knowledgeOverlays = overlayConfiguration.knowledgeOverlays;
      const result = await api('/admin/api/profiles/Dev/draft', {
        method: 'PUT', body: JSON.stringify({ configuration, reason })
      });
      setMessage(`Overlay changes saved as Dev draft ${result.revisionId}. Validate and replay before activation.`, false, 'knowledge-overlay-result');
      await loadProfile();
      $('knowledge-revision').value = result.revisionId;
      await loadKnowledge();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'knowledge-overlay-result');
    }
  }

  async function openKnowledgeFromTrace(sourceId = '') {
    const trace = state.selectedTrace?.trace;
    if (!trace) return;
    const revisionId = trace.events.find(event => event.configRevision)?.configRevision;
    if (!revisionId) {
      setKnowledgePageStatus('This trace does not contain a profile revision ID, so its exact knowledge version cannot be selected.', true);
      return;
    }
    const profile = state.selectedTrace.environment;
    if (selectedProfile() !== profile) {
      $('profile-select').value = profile;
      await loadProfile();
    }
    if (!Array.from($('knowledge-revision').options).some(option => option.value === revisionId))
      $('knowledge-revision').add(new Option(`TRACE · ${revisionId}`, revisionId));
    $('knowledge-revision').value = revisionId;
    $('knowledge-kind').value = sourceId.startsWith('lore-') ? 'passage' : 'all';
    $('knowledge-query').value = sourceId.replace(/^(item|robot|npc|recipe|module|robotModule):/i, '');
    state.knowledge.offset = 0;
    await loadKnowledge();
    $('knowledge-panel').scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  async function refreshLiveKnowledgeStatus(profile = selectedProfile()) {
    const statusElement = $('live-knowledge-status');
    const knowledgeStatusElement = $('knowledge-live-status');
    try {
      const status = await api(`/admin/api/live-knowledge/status?environment=${encodeURIComponent(profile)}`);
      const age = Number.isFinite(status.captureAgeMinutes) ? `${status.captureAgeMinutes.toFixed(1)} min old` : 'no current snapshot';
      const hash = status.contentHash ? ` · hash ${status.contentHash.slice(0, 12)}` : '';
      const provider = status.provider || 'no provider recorded';
      const schema = status.schemaVersion ? ` · schema ${status.schemaVersion}` : '';
      const captured = status.capturedAtUtc
        ? ` · captured ${new Date(status.capturedAtUtc).toLocaleString()} UTC`
        : status.latestFinalizedAtUtc
          ? ` · latest archive captured ${new Date(status.latestFinalizedAtUtc).toLocaleString()} UTC`
          : '';
      const summary = `${profile} season data: ${status.freshness} · provider ${provider}${schema} · ${age}${captured} · ${status.completedSeasonCount} archived season(s)${hash}`;
      statusElement.textContent = summary;
      knowledgeStatusElement.textContent = `${summary}. This is runtime-supplied, profile-scoped, read-only data; refresh or finalize it through the game snapshot pipeline.`;
    } catch (error) {
      statusElement.textContent = `${profile} season data status unavailable (${error.message}).`;
      knowledgeStatusElement.textContent = `${profile} live snapshot metadata unavailable (${error.message}). Live facts are read-only and originate from the game runtime.`;
    }
  }

  async function loadProfiles() {
    state.profiles = await api('/admin/api/profiles');
    const live = state.profiles.find(profile => profile.profile === 'Live');
    $('profile-select').options[1].textContent = live?.enabled ? 'Live' : 'Live (disabled)';
    await loadProfile();
  }

  function getReason() { return $('profile-reason').value.trim() || null; }

  async function saveDraft() {
    try {
      const configuration = profileRequest();
      const result = await api(`/admin/api/profiles/${encodeURIComponent(selectedProfile())}/draft`, {
        method: 'PUT', body: JSON.stringify({ configuration, reason: getReason() })
      });
      setMessage(`Draft saved: ${result.revisionId}`, false, 'profile-operation-result');
      await loadProfile();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function validateDraft() {
    try {
      const result = await api(`/admin/api/profiles/${encodeURIComponent(selectedProfile())}/validate`, {
        method: 'POST', body: JSON.stringify(profileRequest())
      });
      setMessage(result.valid ? 'Configuration is valid.' : result.errors.join(' '), !result.valid, 'profile-operation-result');
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function activateRevision() {
    const revisionId = $('revision-select').value;
    if (selectedProfile() === 'Live')
      return setMessage('Live revisions change only through explicit Dev promotion. Use rollback to restore a prior revision.', true, 'profile-operation-result');
    if (!revisionIsDraft() || !revisionId) return setMessage('Choose a saved draft revision first.', true, 'profile-operation-result');
    try {
      const result = await api(`/admin/api/profiles/${encodeURIComponent(selectedProfile())}/activate`, {
        method: 'POST', body: JSON.stringify({ revisionId, reason: getReason() })
      });
      setMessage(`Activated revision ${result.revisionId}.`, false, 'profile-operation-result');
      await loadProfile();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function promoteRevision() {
    const sourceRevisionId = $('revision-select').value;
    if (selectedProfile() !== 'Dev' || !sourceRevisionId) return;
    if (!window.confirm(`Promote Dev revision ${sourceRevisionId} to Live? Live answers will change.`)) return;
    try {
      const result = await api('/admin/api/profiles/live/promote', {
        method: 'POST', body: JSON.stringify({ sourceRevisionId, reason: getReason() })
      });
      setMessage(`Promoted as Live revision ${result.revisionId}.`, false, 'profile-operation-result');
      $('profile-select').value = 'Live';
      await loadProfile();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function rollbackProfile() {
    if (selectedProfile() === 'Live' && !window.confirm('Roll back Live to its previous activated revision?')) return;
    try {
      const result = await api(`/admin/api/profiles/${encodeURIComponent(selectedProfile())}/rollback`, {
        method: 'POST', body: JSON.stringify({ reason: getReason() })
      });
      setMessage(`Rolled back as revision ${result.revisionId}.`, false, 'profile-operation-result');
      await loadProfile();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function stageBundle() {
    const file = $('bundle-file').files[0];
    if (!file) return setMessage('Choose a knowledge bundle JSON file.', true, 'profile-operation-result');
    try {
      const bytes = await file.arrayBuffer();
      const bundle = await api('/admin/api/bundles', { method: 'POST', body: bytes, contentType: 'application/json' });
      setMessage(`Bundle staged and validated: ${bundle.version}`, false, 'profile-operation-result');
      $('bundle-file').value = '';
      await loadBundles();
      $('profile-bundle').value = bundle.version;
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    }
  }

  async function loadEvaluations() {
    const profile = selectedProfile();
    state.evaluations = await api(`/admin/api/evaluations?environment=${encodeURIComponent(profile)}&limit=100`);
    const available = new Set(state.evaluations.map(example => example.exampleId));
    state.selectedEvaluationIds = new Set(Array.from(state.selectedEvaluationIds).filter(id => available.has(id)));
    renderEvaluations();
  }

  function renderEvaluations() {
    const container = $('evaluation-list');
    if (!state.evaluations.length) {
      container.replaceChildren(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'No reviewed evaluation cases for this profile.' }));
      updateReplayButton();
      return;
    }
    container.replaceChildren(...state.evaluations.map(example => {
      const row = document.createElement('label');
      row.className = 'evaluation-row';
      const check = document.createElement('input');
      check.type = 'checkbox';
      check.checked = state.selectedEvaluationIds.has(example.exampleId);
      check.addEventListener('change', () => {
        if (check.checked) state.selectedEvaluationIds.add(example.exampleId);
        else state.selectedEvaluationIds.delete(example.exampleId);
        updateReplayButton();
      });
      const copy = document.createElement('span');
      const question = document.createElement('strong');
      question.textContent = example.question;
      const meta = document.createElement('small');
      meta.textContent = `${example.turns?.length ?? 1} turn${(example.turns?.length ?? 1) === 1 ? '' : 's'} · ${example.expectedIntent || 'intent not set'} · ${example.expectedProperties.join(', ') || 'no expected properties'} · ${new Date(example.createdAtUtc).toLocaleString()}`;
      copy.append(question, meta);
      row.append(check, copy);
      return row;
    }));
    updateReplayButton();
  }

  function updateReplayButton() {
    const profile = state.profileDetails?.summary;
    $('run-replay').disabled = !state.storageAvailable || !profile?.enabled || !$('replay-draft-revision').value || state.selectedEvaluationIds.size === 0;
  }

  async function runReplay() {
    const details = state.profileDetails;
    const draftRevisionId = $('replay-draft-revision').value;
    if (!details || !draftRevisionId || state.selectedEvaluationIds.size === 0) return;
    const selected = Array.from(state.selectedEvaluationIds).slice(0, 100);
    $('run-replay').disabled = true;
    setMessage(`Replaying ${selected.length} case${selected.length === 1 ? '' : 's'} against the active and draft revisions.`, false, 'profile-operation-result');
    try {
      const replay = await api('/admin/api/replays', {
        method: 'POST', body: JSON.stringify({
          environment: selectedProfile(),
          draftRevisionId,
          exampleIds: selected,
          liveKnowledgeFixtureId: $('live-knowledge-fixture').value || null
        })
      });
      const persisted = await api(`/admin/api/replays/${encodeURIComponent(replay.replayId)}?environment=${encodeURIComponent(replay.environment)}`);
      renderReplay(persisted);
      setMessage(`Replay ${persisted.replayId} saved.`, false, 'profile-operation-result');
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'profile-operation-result');
    } finally {
      updateReplayButton();
    }
  }

  function renderReplay(replay) {
    const container = $('replay-results');
    container.replaceChildren();
    const heading = document.createElement('h3');
    heading.textContent = `Replay ${replay.replayId} · active ${replay.activeRevisionId} → candidate ${replay.candidateRevisionId}`;
    container.append(heading);
    if (replay.contentExpired) {
      container.append(Object.assign(document.createElement('p'), { className: 'muted', textContent: 'Replay content expired under the configured retention policy.' }));
      return;
    }
    for (const result of replay.results) {
      const card = document.createElement('article');
      card.className = 'replay-case';
      const question = document.createElement('strong');
      question.textContent = `${result.turns?.length ?? 1} turn${(result.turns?.length ?? 1) === 1 ? '' : 's'} · ${result.question}`;
      const expected = document.createElement('p');
      expected.className = 'muted';
      expected.textContent = `Reviewed expectation: ${result.expectedIntent || 'not specified'} · ${result.expectedProperties.join(', ') || 'no properties'}`;
      card.append(question, expected);
      const turns = result.turns?.length ? result.turns : [{
        question: result.question,
        expected: { expectedScope: null, expectedIntent: result.expectedIntent, expectedProperties: result.expectedProperties },
        active: result.active,
        candidate: result.candidate
      }];
      turns.forEach((turn, index) => {
        const turnCard = document.createElement('section');
        turnCard.className = 'replay-turn';
        const turnHeading = document.createElement('h4');
        turnHeading.textContent = `Turn ${index + 1}/${turns.length}: ${turn.question}`;
        const expectation = turn.expected || {};
        const expectationText = document.createElement('p');
        expectationText.className = 'muted';
        expectationText.textContent = `Expected: ${expectation.expectedScope || 'scope any'} · ${expectation.expectedIntent || 'intent any'} · ${expectation.expectedEntity || 'entity any'} · sources ${expectation.expectedSourceIds?.join(', ') || 'any'} · required ${expectation.requiredFacts?.join(', ') || 'none'} · forbidden ${expectation.forbiddenClaims?.join(', ') || 'none'} · properties ${expectation.expectedProperties?.join(', ') || 'none'}`;
        const routeChanged = turn.active.intent !== turn.candidate.intent || turn.active.scope !== turn.candidate.scope || turn.active.status !== turn.candidate.status;
        const activeSources = [...(turn.active.selectedSourceIds ?? [])].sort().join('|');
        const candidateSources = [...(turn.candidate.selectedSourceIds ?? [])].sort().join('|');
        const changeSummary = document.createElement('p');
        changeSummary.className = 'muted';
        changeSummary.textContent = `Active vs Draft: route ${routeChanged ? 'changed' : 'same'} · evidence ${activeSources === candidateSources ? 'same' : 'changed'} · resolved entity ${turn.active.structuredFactsSummary === turn.candidate.structuredFactsSummary ? 'same' : 'changed'} · wording ${turn.active.answer === turn.candidate.answer ? 'same' : 'changed'}`;
        turnCard.append(turnHeading, expectationText, changeSummary);
        const columns = document.createElement('div');
        columns.className = 'replay-columns';
        for (const [label, output] of [['Active', turn.active], ['Draft', turn.candidate]]) {
          const column = document.createElement('section');
          column.className = 'replay-column';
          const title = document.createElement('h4');
          const parsedIntent = output.intent || 'intent unknown';
          const effectiveIntent = output.effectiveIntent || parsedIntent;
          const focus = output.effectiveFocus ? ` · focus ${output.effectiveFocus}` : '';
          title.textContent = `${label} · ${output.status} · ${output.scope || 'scope unknown'}`;
          const route = document.createElement('p');
          route.className = 'muted';
          route.textContent = `Route: ${parsedIntent} → ${effectiveIntent}${focus} · resolver ${output.resolverOutcome || 'not recorded'}`;
          const entities = document.createElement('p');
          entities.textContent = `Question entities: ${output.entities?.join(', ') || 'none'} · data: ${output.structuredFactsSummary || 'none'}`;
          const resolvedEntities = document.createElement('p');
          const resolved = (output.resolverReferences ?? []).map(reference =>
            reference.displayName ? `${reference.canonicalName} (${reference.displayName})` : reference.canonicalName);
          resolvedEntities.textContent = `Resolved entities: ${resolved.join(', ') || 'none'}`;
          const query = document.createElement('p');
          query.textContent = `Query: ${output.searchQuery || 'none'}`;
          const sources = document.createElement('p');
          sources.textContent = `Sources: ${output.selectedSourceIds?.join(', ') || 'none'}`;
          const liveKnowledge = output.liveKnowledge;
          const liveStatus = document.createElement('p');
          liveStatus.className = 'muted';
          liveStatus.textContent = liveKnowledge
            ? `Season data: ${liveKnowledge.freshness} · ${Number.isFinite(liveKnowledge.captureAgeMinutes) ? `${liveKnowledge.captureAgeMinutes.toFixed(1)} min old` : 'no current snapshot'} · ${liveKnowledge.completedSeasonCount} archived season(s)`
            : 'Season data: not attached to this replay.';
          const metadata = output.metadata;
          const tuning = document.createElement('p');
          tuning.className = 'muted';
          tuning.textContent = metadata ? `Model ${metadata.modelId} · revision ${metadata.profileRevisionId} · bundle ${metadata.bundleVersion} · temp ${metadata.answerTemperature} · top-p ${metadata.answerTopP} · history ${metadata.conversationHistoryTurns}/${metadata.conversationHistoryCharacters}` : '';
          const answer = document.createElement('p');
          answer.textContent = output.answer || 'No answer text.';
          column.append(title, route, entities, resolvedEntities, query, sources, liveStatus, tuning, answer);
          columns.append(column);
        }
        turnCard.append(columns);
        card.append(turnCard);
      });
      container.append(card);
    }
  }

  const intents = ['', 'StructuredItem', 'StructuredRobot', 'StructuredNpc', 'StructuredExtension', 'StructuredModuleCatalog', 'MechanicsLore', 'Combined', 'SmallTalk', 'Unsupported'];
  const scopes = ['', 'Game', 'SmallTalk', 'OutOfScope', 'Ambiguous'];
  function makeField(labelText, field, value = '', multiline = false, placeholder = '') {
    const label = document.createElement('label');
    label.textContent = labelText;
    const input = document.createElement(multiline ? 'textarea' : 'input');
    input.dataset.field = field;
    input.value = value ?? '';
    if (multiline) input.rows = 2;
    if (placeholder) input.placeholder = placeholder;
    label.append(input);
    const fieldHelp = {
      expectedEntity: 'Name the entity the resolver should select; use its canonical or visible name.',
      expectedSourceIds: 'Use exact source IDs from trace retrieval to check whether expected evidence was selected.',
      requiredFacts: 'Reviewer checklist only: the current replay does not automatically score these phrases.',
      forbiddenClaims: 'Reviewer checklist only: the current replay does not automatically score these phrases.',
      expectedProperties: 'Stored operator labels only; these are not currently evaluated as semantic assertions.'
    }[field];
    if (fieldHelp) {
      const help = document.createElement('small');
      help.className = 'field-help';
      help.textContent = fieldHelp;
      label.append(help);
    }
    return label;
  }

  function makeSelect(labelText, field, values, selected = '') {
    const label = document.createElement('label');
    label.textContent = labelText;
    const select = document.createElement('select');
    select.dataset.field = field;
    for (const value of values) select.add(new Option(value || 'Not specified', value));
    select.value = selected ?? '';
    label.append(select);
    const category = field === 'expectedScope' ? 'Scope' : field === 'expectedIntent' ? 'Intent' : null;
    if (category) {
      updateChoiceHelp(select, category);
      select.addEventListener('change', () => updateChoiceHelp(select, category));
    }
    return label;
  }

  function createEvaluationTurn(turn = {}) {
    const row = document.createElement('fieldset');
    row.className = 'evaluation-turn';
    row.append(makeField('Player question', 'question', turn.question ?? '', true));
    const expectations = document.createElement('div');
    expectations.className = 'evaluation-turn-grid';
    expectations.append(
      makeSelect('Expected scope', 'expectedScope', scopes, turn.expectedScope),
      makeSelect('Expected intent', 'expectedIntent', intents, turn.expectedIntent),
      makeField('Resolved entity', 'expectedEntity', turn.expectedEntity ?? ''),
      makeField('Source IDs (comma separated)', 'expectedSourceIds', (turn.expectedSourceIds ?? []).join(', ')),
      makeField('Required facts (comma separated)', 'requiredFacts', (turn.requiredFacts ?? []).join(', ')),
      makeField('Forbidden claims (comma separated)', 'forbiddenClaims', (turn.forbiddenClaims ?? []).join(', ')),
      makeField('Other expected properties (comma separated)', 'expectedProperties', (turn.expectedProperties ?? []).join(', '))
    );
    row.append(expectations);
    const controls = document.createElement('div');
    controls.className = 'evaluation-turn-controls';
    const moveUp = Object.assign(document.createElement('button'), { type: 'button', className: 'quiet-button', textContent: 'Move up' });
    const moveDown = Object.assign(document.createElement('button'), { type: 'button', className: 'quiet-button', textContent: 'Move down' });
    const remove = Object.assign(document.createElement('button'), { type: 'button', className: 'quiet-button', textContent: 'Remove turn' });
    moveUp.addEventListener('click', () => {
      const previous = row.previousElementSibling;
      if (previous) row.parentElement.insertBefore(row, previous);
    });
    moveDown.addEventListener('click', () => {
      const next = row.nextElementSibling;
      if (next) row.parentElement.insertBefore(next, row);
    });
    remove.addEventListener('click', () => {
      if (row.parentElement.children.length > 1) {
        row.remove();
        $('add-evaluation-turn').disabled = false;
      }
    });
    controls.append(moveUp, moveDown, remove);
    row.append(controls);
    return row;
  }

  function addEvaluationTurn(turn = {}) {
    const list = $('evaluation-turn-list');
    if (list.children.length >= 12) return;
    list.append(createEvaluationTurn(turn));
    $('add-evaluation-turn').disabled = list.children.length >= 12;
  }

  function capturedEvaluationQuestions(events) {
    const eventWithContext = [...(events ?? [])].reverse().find(event => Array.isArray(event.contextTurns));
    const historyQuestions = (eventWithContext?.contextTurns ?? [])
      .filter(turn => turn?.role === 'user' && typeof turn.content === 'string')
      .map(turn => turn.content.trim())
      .filter(Boolean);
    const currentQuestion = [...(events ?? [])].reverse()
      .find(event => typeof event.question === 'string' && event.question.trim())?.question.trim() ?? '';
    const questions = historyQuestions.slice(-11);
    const currentMatchesLast = Boolean(currentQuestion && questions.length &&
      questions[questions.length - 1].localeCompare(currentQuestion, undefined, { sensitivity: 'accent' }) === 0);
    if (currentQuestion && !currentMatchesLast) questions.push(currentQuestion);
    return { questions: questions.slice(-12), usedHistory: historyQuestions.length > 0 };
  }

  function resetEvaluationTurns(questions) {
    $('evaluation-turn-list').replaceChildren();
    for (const question of questions ?? []) addEvaluationTurn({ question });
    $('add-evaluation-turn').disabled = $('evaluation-turn-list').children.length >= 12;
    $('evaluation-note').value = '';
  }

  function readEvaluationTurns() {
    return Array.from($('evaluation-turn-list').children).map(row => {
      const get = field => row.querySelector(`[data-field="${field}"]`).value.trim();
      const list = field => get(field).split(',').map(value => value.trim()).filter(Boolean);
      return {
        question: get('question'),
        expectedScope: get('expectedScope') || null,
        expectedIntent: get('expectedIntent') || null,
        expectedEntity: get('expectedEntity') || null,
        expectedSourceIds: list('expectedSourceIds'),
        requiredFacts: list('requiredFacts'),
        forbiddenClaims: list('forbiddenClaims'),
        expectedProperties: list('expectedProperties')
      };
    });
  }

  async function sendFeedback(event) {
    event.preventDefault();
    if (!state.selectedTrace) return;
    try {
      await api(`/admin/api/traces/${encodeURIComponent(state.selectedTrace.requestId)}/feedback?environment=${encodeURIComponent(state.selectedTrace.environment)}`, {
        method: 'POST', body: JSON.stringify({ label: $('feedback-label').value, note: $('feedback-note').value.trim() || null })
      });
      setMessage('Feedback saved. It does not alter routing or the active profile.', false, 'review-result');
      $('feedback-note').value = '';
      await loadTraces();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'review-result');
    }
  }

  async function saveEvaluation(event) {
    event.preventDefault();
    if (!state.selectedTrace) return;
    try {
      const turns = readEvaluationTurns();
      if (turns.length < 1 || turns.some(turn => !turn.question))
        throw new Error('Each evaluation turn needs a question.');
      const first = turns[0];
      const result = await api(`/admin/api/evaluations?environment=${encodeURIComponent(state.selectedTrace.environment)}`, {
        method: 'POST', body: JSON.stringify({
          requestId: state.selectedTrace.requestId,
          expectedIntent: first.expectedIntent,
          expectedProperties: first.expectedProperties,
          turns,
          note: $('evaluation-note').value.trim() || null
        })
      });
      setMessage(`Reviewed evaluation case saved: ${result.exampleId}`, false, 'review-result');
      $('evaluation-note').value = '';
      await loadEvaluations();
    } catch (error) {
      if (error.message !== 'unauthorized') setMessage(error.message, true, 'review-result');
    }
  }

  $('token-form').addEventListener('submit', event => {
    event.preventDefault();
    const token = $('token-input').value.trim();
    if (token.length < 32) return;
    state.token = token;
    sessionStorage.setItem(tokenKey, token);
    $('token-input').value = '';
    dialog.close();
    refreshStatus();
  });
  $('cancel-token').addEventListener('click', () => dialog.close());
  $('logout').addEventListener('click', () => logout());
  $('refresh-status').addEventListener('click', refreshStatus);
  $('glossary-search').addEventListener('input', () => renderGlossary(state.glossary));
  $('refresh-profiles').addEventListener('click', () => loadProfiles().catch(error => setMessage(error.message, true, 'profile-operation-result')));
  $('profile-select').addEventListener('change', () => loadProfile().catch(error => setMessage(error.message, true, 'profile-operation-result')));
  $('refresh-knowledge').addEventListener('click', () => { state.knowledge.offset = 0; loadKnowledge(); });
  $('knowledge-kind').addEventListener('change', () => { state.knowledge.offset = 0; loadKnowledge(); });
  $('knowledge-language').addEventListener('change', () => { state.knowledge.offset = 0; loadKnowledge(); });
  $('knowledge-query').addEventListener('keydown', event => {
    if (event.key === 'Enter') { event.preventDefault(); state.knowledge.offset = 0; loadKnowledge(); }
  });
  $('knowledge-previous').addEventListener('click', () => { state.knowledge.offset = Math.max(0, state.knowledge.offset - 25); loadKnowledge(); });
  $('knowledge-next').addEventListener('click', () => { state.knowledge.offset += 25; loadKnowledge(); });
  $('knowledge-revision').addEventListener('change', () => {
    state.knowledge.offset = 0;
    state.knowledge.dirty = false;
    loadKnowledge();
  });
  $('knowledge-alias-form').addEventListener('submit', event => {
    event.preventDefault();
    try {
      const record = state.knowledge.selectedRecord;
      if (!record || !['item', 'robot', 'robotModule', 'npc'].includes(record.recordKind))
        throw new Error('Select an item, robot, robot module, or NPC record first.');
      const phrase = $('knowledge-alias-phrase').value.trim();
      const provenance = $('knowledge-alias-provenance').value.trim();
      if (!phrase || !provenance) throw new Error('Alias phrase and provenance are required.');
      addKnowledgeOverlay({
        overlayId: newOverlayId('alias'), kind: 'entity_alias', languageId: record.languageId ?? languageForOverlay(),
        phrase, entityKind: record.recordKind, canonicalDefinitionName: record.canonicalKey,
        sourceCategory: null, text: null, provenance
      });
      $('knowledge-alias-phrase').value = '';
      $('knowledge-alias-provenance').value = '';
      setMessage('Alias added to the local draft preview. Save, validate, and replay it before activation.', false, 'knowledge-overlay-result');
    } catch (error) { setMessage(error.message, true, 'knowledge-overlay-result'); }
  });
  $('knowledge-passage-form').addEventListener('submit', event => {
    event.preventDefault();
    try {
      const text = $('knowledge-passage-text').value.trim();
      const provenance = $('knowledge-passage-provenance').value.trim();
      if (!text || !provenance) throw new Error('Passage text and provenance are required.');
      addKnowledgeOverlay({
        overlayId: newOverlayId('passage'), kind: 'curated_passage', languageId: languageForOverlay(),
        phrase: null, entityKind: null, canonicalDefinitionName: null,
        sourceCategory: $('knowledge-passage-category').value, text, provenance
      });
      $('knowledge-passage-text').value = '';
      $('knowledge-passage-provenance').value = '';
      setMessage('Passage added to the local draft preview. Save, validate, and replay it before activation.', false, 'knowledge-overlay-result');
    } catch (error) { setMessage(error.message, true, 'knowledge-overlay-result'); }
  });
  $('save-knowledge-overlays').addEventListener('click', saveKnowledgeOverlays);
  $('inspect-knowledge-from-trace').addEventListener('click', () => openKnowledgeFromTrace());
  $('revision-select').addEventListener('change', () => {
    $('activate-draft').disabled = !state.profileDetails?.summary.enabled || selectedProfile() === 'Live' || !revisionIsDraft();
    $('promote-live').disabled = !state.profileDetails?.summary.enabled || selectedProfile() !== 'Dev' || !revisionIsAvailable();
    updateReplayButton();
  });
  $('replay-draft-revision').addEventListener('change', updateReplayButton);
  $('live-knowledge-fixture').addEventListener('change', updateReplayButton);
  $('save-draft').addEventListener('click', saveDraft);
  $('validate-draft').addEventListener('click', validateDraft);
  $('activate-draft').addEventListener('click', activateRevision);
  $('promote-live').addEventListener('click', promoteRevision);
  $('rollback-profile').addEventListener('click', rollbackProfile);
  $('stage-bundle').addEventListener('click', stageBundle);
  $('refresh-evaluations').addEventListener('click', () => loadEvaluations().catch(error => setMessage(error.message, true, 'review-result')));
  $('add-evaluation-turn').addEventListener('click', () => addEvaluationTurn());
  $('run-replay').addEventListener('click', runReplay);
  $('feedback-form').addEventListener('submit', sendFeedback);
  $('evaluation-form').addEventListener('submit', saveEvaluation);
  $('refresh-traces').addEventListener('click', loadTraces);
  $('filters').addEventListener('submit', event => { event.preventDefault(); loadTraces(); });
  $('export-trace').addEventListener('click', exportTrace);
  if (state.token) refreshStatus(); else dialog.showModal();
})();
