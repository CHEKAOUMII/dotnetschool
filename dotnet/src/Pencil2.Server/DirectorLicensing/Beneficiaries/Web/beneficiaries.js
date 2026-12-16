/* Stage 16 beneficiaries dashboard (P16, V20).
   Arabic RTL, owner-authenticated reads from /api/v1/platform/beneficiaries*.
   No rows are ever fabricated client-side: an empty table means the registry
   returned no institutions for the current filters. */
(function () {
  'use strict';

  var UNSET = '__unset__';
  var PAGE_SIZE = 50;
  var state = {
    q: '',
    academy: '',
    directorate: '',
    commune: '',
    cycle: '',
    activity: '',
    archiveStatus: '',
    licenseKind: '',
    page: 1
  };
  var summary = null;
  var listTotal = 0;
  var lastDetailTrigger = null;
  var searchTimer = null;
  var loading = false;

  var elements = {};
  [
    'status-sentence', 'generated-at', 'error-banner', 'error-message', 'refresh-button', 'retry-button',
    'count-registered', 'count-benefited', 'count-active', 'count-trial', 'count-archived', 'count-expiring',
    'filters', 'filter-search', 'filter-academy', 'filter-directorate', 'filter-commune', 'filter-cycle',
    'filter-archive', 'filter-license', 'clear-filters',
    'geo-academies', 'geo-directorates', 'geo-communes', 'cycle-list',
    'table-wrap', 'rows', 'total-label', 'page-label', 'prev-page', 'next-page',
    'detail-dialog', 'detail-title', 'detail-body', 'detail-close'
  ].forEach(function (id) { elements[id] = document.getElementById(id); });

  var numberFormat = new Intl.NumberFormat('ar-MA-u-nu-latn');
  var dateFormat = new Intl.DateTimeFormat('ar-MA-u-nu-latn', {
    dateStyle: 'medium', timeStyle: 'short', timeZone: 'Africa/Casablanca'
  });

  function formatNumber(value) {
    return typeof value === 'number' ? numberFormat.format(value) : '—';
  }

  function formatDateTime(iso) {
    if (!iso) { return '—'; }
    var date = new Date(iso);
    return Number.isNaN(date.getTime()) ? '—' : dateFormat.format(date);
  }

  function unspecified(value) {
    return value === null || value === undefined || value === '' ? 'غير محدد' : value;
  }

  function setStatus(message, tone) {
    var node = elements['status-sentence'];
    node.textContent = message;
    node.dataset.tone = tone || 'ready';
  }

  function showError(message) {
    elements['error-message'].textContent = message;
    elements['error-banner'].hidden = false;
  }

  function hideError() {
    elements['error-banner'].hidden = true;
  }

  function buildQuery(withPaging) {
    var params = new URLSearchParams();
    if (state.q) { params.set('q', state.q); }
    if (state.academy) { params.set('academy', state.academy); }
    if (state.directorate) { params.set('directorate', state.directorate); }
    if (state.commune) { params.set('commune', state.commune); }
    if (state.cycle) { params.set('cycle', state.cycle); }
    if (state.activity) { params.set('activity', state.activity); }
    if (state.archiveStatus) { params.set('archiveStatus', state.archiveStatus); }
    if (state.licenseKind) { params.set('licenseKind', state.licenseKind); }
    if (withPaging) {
      params.set('page', String(state.page));
      params.set('pageSize', String(PAGE_SIZE));
    }
    var query = params.toString();
    return query ? '?' + query : '';
  }

  function fetchJson(url) {
    return fetch(url, { credentials: 'same-origin', headers: { Accept: 'application/json' } })
      .then(function (response) {
        if (response.status === 401) {
          clearSensitiveData();
          throw new Error('انتهت جلسة المالك. سجّل الدخول من جديد ثم حدّث الصفحة.');
        }
        if (!response.ok) {
          return response.json().catch(function () { return {}; }).then(function (body) {
            var message = body && body.message ? body.message : 'تعذّرت القراءة من الخادم (رمز ' + response.status + ').';
            throw new Error(message);
          });
        }
        return response.json();
      });
  }

  function clearSensitiveData() {
    summary = null;
    listTotal = 0;
    ['count-registered', 'count-benefited', 'count-active', 'count-trial', 'count-archived', 'count-expiring']
      .forEach(function (id) { elements[id].textContent = '—'; });
    elements['rows'].replaceChildren();
    elements['total-label'].textContent = '—';
    elements['page-label'].textContent = '—';
    elements['generated-at'].textContent = '—';
    elements['generated-at'].removeAttribute('datetime');
    if (elements['detail-dialog'].open) { elements['detail-dialog'].close(); }
    elements['detail-body'].replaceChildren();
  }

  function renderCards() {
    if (!summary) { return; }
    elements['count-registered'].textContent = formatNumber(summary.registered);
    elements['count-benefited'].textContent = formatNumber(summary.benefited);
    elements['count-active'].textContent = formatNumber(summary.active);
    elements['count-trial'].textContent = formatNumber(summary.trial);
    elements['count-archived'].textContent = formatNumber(summary.archived);
    elements['count-expiring'].textContent = formatNumber(summary.expiringWithin7Days);
    document.querySelectorAll('.card[data-activity]').forEach(function (card) {
      var value = card.getAttribute('data-activity') || '';
      card.setAttribute('aria-pressed', String(state.activity === value));
    });
    var generated = elements['generated-at'];
    generated.textContent = formatDateTime(summary.generatedAtUtc);
    if (summary.generatedAtUtc) { generated.setAttribute('datetime', summary.generatedAtUtc); }
  }

  function chipButton(label, count, pressed, onToggle) {
    var item = document.createElement('li');
    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'chip';
    button.setAttribute('aria-pressed', String(pressed));
    var name = document.createElement('span');
    name.textContent = label;
    var badge = document.createElement('span');
    badge.className = 'chip-count';
    badge.textContent = formatNumber(count);
    button.append(name, badge);
    button.addEventListener('click', onToggle);
    item.appendChild(button);
    return item;
  }

  function emptyChip(message) {
    var item = document.createElement('li');
    item.className = 'chip-empty';
    item.textContent = message;
    return item;
  }

  function refillChips(listElement, entries, emptyMessage) {
    listElement.replaceChildren();
    if (!entries.length) {
      listElement.appendChild(emptyChip(emptyMessage));
      return;
    }
    entries.forEach(function (entry) { listElement.appendChild(entry); });
  }

  function renderGeography() {
    if (!summary) { return; }
    var academies = (summary.academies || []).map(function (entry) {
      var value = entry.academy === null ? UNSET : entry.academy;
      return chipButton(unspecified(entry.academy), entry.count, state.academy === value, function () {
        state.academy = state.academy === value ? '' : value;
        state.directorate = '';
        state.commune = '';
        state.page = 1;
        syncFilterControls();
        loadAll();
      });
    });
    refillChips(elements['geo-academies'], academies, 'لا جهات ضمن المرشحات الحالية.');

    var directorates = (summary.directorates || [])
      .filter(function (entry) { return !state.academy || (entry.academy === null ? UNSET : entry.academy) === state.academy; })
      .map(function (entry) {
        var value = entry.directorate === null ? UNSET : entry.directorate;
        return chipButton(unspecified(entry.directorate), entry.count, state.directorate === value, function () {
          state.directorate = state.directorate === value ? '' : value;
          state.commune = '';
          state.page = 1;
          syncFilterControls();
          loadAll();
        });
      });
    refillChips(elements['geo-directorates'], directorates, 'لا مديريات ضمن المرشحات الحالية.');

    var communes = (summary.communes || [])
      .filter(function (entry) {
        return (!state.academy || (entry.academy === null ? UNSET : entry.academy) === state.academy)
          && (!state.directorate || (entry.directorate === null ? UNSET : entry.directorate) === state.directorate);
      })
      .map(function (entry) {
        var value = entry.commune === null ? UNSET : entry.commune;
        return chipButton(unspecified(entry.commune), entry.count, state.commune === value, function () {
          state.commune = state.commune === value ? '' : value;
          state.page = 1;
          syncFilterControls();
          loadAll();
        });
      });
    refillChips(elements['geo-communes'], communes, 'لا جماعات ضمن المرشحات الحالية.');

    var cycles = (summary.cycles || []).map(function (entry) {
      var value = entry.cycle || '';
      return chipButton(unspecified(entry.cycle), entry.count, state.cycle === value && value !== '', function () {
        state.cycle = state.cycle === value ? '' : value;
        state.page = 1;
        syncFilterControls();
        loadAll();
      });
    });
    refillChips(elements['cycle-list'], cycles, 'لا أسلاك ضمن المرشحات الحالية.');
  }

  function fillSelect(select, values, selected, allLabel) {
    var current = select.value;
    select.replaceChildren();
    var all = document.createElement('option');
    all.value = '';
    all.textContent = allLabel;
    select.appendChild(all);
    values.forEach(function (value) {
      var option = document.createElement('option');
      option.value = value === null ? UNSET : value;
      option.textContent = unspecified(value);
      if (option.value === selected) { option.selected = true; }
      select.appendChild(option);
    });
    if (current && select.querySelector('option[value="' + CSS.escape(current) + '"]')) {
      select.value = current;
    }
    if (selected) { select.value = selected; }
  }

  function renderFilterOptions() {
    if (!summary) { return; }
    var academyValues = (summary.academies || []).map(function (e) { return e.academy; });
    fillSelect(elements['filter-academy'], academyValues, state.academy, 'كل الجهات');

    var directorateValues = [];
    (summary.directorates || []).forEach(function (e) {
      if (!state.academy || (e.academy === null ? UNSET : e.academy) === state.academy) {
        if (directorateValues.indexOf(e.directorate) === -1) { directorateValues.push(e.directorate); }
      }
    });
    fillSelect(elements['filter-directorate'], directorateValues, state.directorate, 'كل المديريات');

    var communeValues = [];
    (summary.communes || []).forEach(function (e) {
      var academyOk = !state.academy || (e.academy === null ? UNSET : e.academy) === state.academy;
      var directorateOk = !state.directorate || (e.directorate === null ? UNSET : e.directorate) === state.directorate;
      if (academyOk && directorateOk && communeValues.indexOf(e.commune) === -1) { communeValues.push(e.commune); }
    });
    fillSelect(elements['filter-commune'], communeValues, state.commune, 'كل الجماعات');

    var cycleValues = (summary.cycles || []).map(function (e) { return e.cycle; }).filter(function (v) { return v !== null; });
    fillSelect(elements['filter-cycle'], cycleValues, state.cycle, 'كل الأسلاك');
  }

  function syncFilterControls() {
    elements['filter-search'].value = state.q;
    elements['filter-academy'].value = state.academy;
    elements['filter-directorate'].value = state.directorate;
    elements['filter-commune'].value = state.commune;
    elements['filter-cycle'].value = state.cycle;
    elements['filter-archive'].value = state.archiveStatus;
    elements['filter-license'].value = state.licenseKind;
  }

  function archiveCell(row) {
    var cell = document.createElement('td');
    if (!row.archiveStatus) {
      cell.textContent = 'لا أرشيف';
      return cell;
    }
    var status = document.createElement('span');
    status.className = 'badge';
    status.textContent = archiveStatusLabel(row.archiveStatus);
    cell.appendChild(status);
    var detail = document.createElement('span');
    detail.className = 'cell-note';
    var text = 'موعد الحذف: ' + formatDateTime(row.archivePurgeAtUtc);
    if (typeof row.archiveDaysRemaining === 'number') {
      text += ' · ' + formatNumber(row.archiveDaysRemaining) + (row.archiveDaysRemaining === 1 ? ' يوم متبقٍ' : ' أيام متبقية');
    }
    detail.textContent = text;
    cell.appendChild(detail);
    return cell;
  }

  function archiveStatusLabel(status) {
    var labels = {
      Archiving: 'قيد الأرشفة', Sealed: 'مؤرشفة ومختومة', Reserved: 'محجوزة للاستلام',
      Restoring: 'قيد الاستعادة', Restored: 'مستلمة', Hold: 'موقوفة للمراجعة',
      PurgePending: 'بانتظار الحذف', PurgeOverdue: 'حذف متأخر', Purging: 'قيد الحذف',
      OperationallyDeleted: 'حُذفت تشغيلياً', BackupExpiryVerified: 'انقضت النسخ الاحتياطية'
    };
    return labels[status] || status;
  }

  function activityLabel(row) {
    if (row.activityStatus === 'Active') { return 'مفعّلة حالياً'; }
    if (row.activityStatus === 'Trial') { return 'قيد التجربة'; }
    return 'مسجّلة';
  }

  function tableCell(text) {
    var cell = document.createElement('td');
    cell.textContent = text;
    return cell;
  }

  function renderTable(list) {
    var tbody = elements['rows'];
    tbody.replaceChildren();
    var items = (list && list.items) || [];
    listTotal = list ? list.total : 0;

    if (!items.length) {
      var row = document.createElement('tr');
      var cell = document.createElement('td');
      cell.colSpan = 9;
      cell.className = 'empty-cell';
      cell.textContent = 'لا توجد مؤسسات مطابقة للمرشحات الحالية. جرّب توسيع البحث أو مسح المرشحات.';
      row.appendChild(cell);
      tbody.appendChild(row);
    } else {
      items.forEach(function (item) {
        var tr = document.createElement('tr');

        var code = tableCell(item.schoolCode || '—');
        code.dir = 'ltr';
        tr.appendChild(code);

        tr.appendChild(tableCell(item.schoolName || '—'));

        var location = document.createElement('td');
        [item.academy, item.directorate, item.commune].forEach(function (part, index) {
          if (index > 0) { location.appendChild(document.createElement('br')); }
          location.appendChild(document.createTextNode(unspecified(part)));
        });
        tr.appendChild(location);

        tr.appendChild(tableCell((item.cycles || []).length ? item.cycles.join('، ') : 'غير محدد'));

        var activity = document.createElement('td');
        var badge = document.createElement('span');
        badge.className = 'badge badge-' + String(item.activityStatus || 'registered').toLowerCase();
        badge.textContent = activityLabel(item);
        activity.appendChild(badge);
        if (item.currentLicenseKind) {
          var license = document.createElement('span');
          license.className = 'cell-note';
          license.textContent = (item.currentLicenseKind === 'Paid' ? 'اشتراك مدفوع' : 'منحة تشغيل')
            + ' حتى ' + formatDateTime(item.currentLicenseEndsAtUtc);
          activity.appendChild(license);
        }
        tr.appendChild(activity);

        tr.appendChild(archiveCell(item));
        tr.appendChild(tableCell(formatDateTime(item.firstBenefitAtUtc)));
        tr.appendChild(tableCell(formatDateTime(item.lastBenefitAtUtc)));

        var action = document.createElement('td');
        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'button button-small';
        button.textContent = 'تفاصيل';
        button.setAttribute('aria-label', 'تفاصيل ' + (item.schoolName || item.schoolCode || 'المؤسسة'));
        button.addEventListener('click', function () { openDetails(item.tenantId, button); });
        action.appendChild(button);
        tr.appendChild(action);

        tbody.appendChild(tr);
      });
    }

    elements['total-label'].textContent = formatNumber(listTotal) + ' مؤسسة مطابقة';
    var pages = Math.max(1, Math.ceil(listTotal / PAGE_SIZE));
    elements['page-label'].textContent = 'صفحة ' + formatNumber(state.page) + ' من ' + formatNumber(pages);
    elements['prev-page'].disabled = state.page <= 1 || loading;
    elements['next-page'].disabled = state.page >= pages || loading;
  }

  function loadAll() {
    if (loading) { return; }
    loading = true;
    hideError();
    elements['table-wrap'].setAttribute('aria-busy', 'true');
    setStatus('جارٍ قراءة المؤسسات من سجل المنصة…', 'loading');

    var summaryRequest = fetchJson('/api/v1/platform/beneficiaries/summary' + buildQuery(false));
    var listRequest = fetchJson('/api/v1/platform/beneficiaries' + buildQuery(true));
    Promise.all([summaryRequest, listRequest]).then(function (results) {
      summary = results[0];
      renderCards();
      renderGeography();
      renderFilterOptions();
      syncFilterControls();
      renderTable(results[1]);
      setStatus('تمت قراءة المؤسسات بنجاح. العدادات والتوزيع والجدول حسب المرشحات الحالية نفسها.', 'ready');
    }).catch(function (error) {
      clearSensitiveDataPartial();
      showError(error.message || 'تعذّرت قراءة البيانات.');
      setStatus('تعذّرت قراءة البيانات. لم تُعرض أي أرقام افتراضية.', 'error');
    }).finally(function () {
      loading = false;
      elements['table-wrap'].setAttribute('aria-busy', 'false');
      elements['prev-page'].disabled = state.page <= 1;
      var pages = Math.max(1, Math.ceil(listTotal / PAGE_SIZE));
      elements['next-page'].disabled = state.page >= pages;
    });
  }

  function clearSensitiveDataPartial() {
    // Keep the last headings readable but drop every institution value.
    ['count-registered', 'count-benefited', 'count-active', 'count-trial', 'count-archived', 'count-expiring']
      .forEach(function (id) { elements[id].textContent = '—'; });
    var tbody = elements['rows'];
    tbody.replaceChildren();
    var row = document.createElement('tr');
    var cell = document.createElement('td');
    cell.colSpan = 9;
    cell.className = 'empty-cell';
    cell.textContent = 'تعذّرت قراءة الجدول. أعد المحاولة.';
    row.appendChild(cell);
    tbody.appendChild(row);
    if (elements['detail-dialog'].open) { elements['detail-dialog'].close(); }
    elements['detail-body'].replaceChildren();
  }

  function definitionList(pairs) {
    var list = document.createElement('dl');
    list.className = 'detail-list';
    pairs.forEach(function (pair) {
      var term = document.createElement('dt');
      term.textContent = pair[0];
      var description = document.createElement('dd');
      description.textContent = pair[1];
      list.append(term, description);
    });
    return list;
  }

  function renderDetails(detail) {
    var body = elements['detail-body'];
    body.replaceChildren();
    var item = detail.beneficiary;
    elements['detail-title'].textContent = item.schoolName || 'بطاقة المؤسسة';

    body.appendChild(definitionList([
      ['الرمز الرسمي', item.schoolCode || '—'],
      ['اسم المؤسسة', item.schoolName || '—'],
      ['الموقع', [item.academy, item.directorate, item.commune].map(unspecified).join(' — ')],
      ['الأسلاك التعليمية', (item.cycles || []).length ? item.cycles.join('، ') : 'غير محدد'],
      ['تاريخ التسجيل في السجل', formatDateTime(item.createdAtUtc)],
      ['حالة النشاط', activityLabel(item)],
      ['مستفيدة فعلياً', item.benefited ? 'نعم' : 'لا'],
      ['الترخيص الحالي', item.currentLicenseKind ? ((item.currentLicenseKind === 'Paid' ? 'اشتراك مدفوع' : 'منحة تشغيل') + ' حتى ' + formatDateTime(item.currentLicenseEndsAtUtc)) : 'لا ترخيص تشغيل سارٍ'],
      ['أول استفادة', formatDateTime(item.firstBenefitAtUtc)],
      ['آخر استفادة', formatDateTime(item.lastBenefitAtUtc)],
      ['حالة الأرشيف', item.archiveStatus ? archiveStatusLabel(item.archiveStatus) : 'لا أرشيف'],
      ['تاريخ قطع التكليف (الأرشيف)', formatDateTime(item.archiveCutoffUtc)],
      ['موعد حذف الأرشيف', formatDateTime(item.archivePurgeAtUtc)],
      ['الأيام المتبقية على المهلة', typeof item.archiveDaysRemaining === 'number' ? formatNumber(item.archiveDaysRemaining) : '—']
    ]));

    var timelineHeading = document.createElement('h3');
    timelineHeading.textContent = 'تسلسل التفعيلات والتجارب والأرشيف';
    body.appendChild(timelineHeading);
    var timeline = document.createElement('ol');
    timeline.className = 'timeline';
    (detail.timeline || []).forEach(function (entry) {
      var li = document.createElement('li');
      var title = document.createElement('span');
      title.className = 'timeline-kind';
      title.textContent = timelineKindLabel(entry.kind) + ': ' + timelineStatusLabel(entry);
      li.appendChild(title);
      var dates = document.createElement('span');
      dates.className = 'cell-note';
      dates.textContent = 'من ' + formatDateTime(entry.startsAtUtc) + ' إلى ' + formatDateTime(entry.endsAtUtc);
      li.appendChild(dates);
      timeline.appendChild(li);
    });
    if (!(detail.timeline || []).length) {
      var none = document.createElement('p');
      none.className = 'panel-note';
      none.textContent = 'لا أحداث مسجلة لهذه المؤسسة ضمن مدة الاحتفاظ.';
      body.appendChild(none);
    } else {
      body.appendChild(timeline);
    }

    var requestsHeading = document.createElement('h3');
    requestsHeading.textContent = 'طلبات مرتبطة بالبطاقة';
    body.appendChild(requestsHeading);
    var requests = document.createElement('ul');
    requests.className = 'timeline';
    (detail.linkedRequests || []).forEach(function (request) {
      var li = document.createElement('li');
      var reference = document.createElement('span');
      reference.className = 'timeline-kind';
      reference.dir = 'ltr';
      reference.textContent = request.id;
      li.appendChild(reference);
      var meta = document.createElement('span');
      meta.className = 'cell-note';
      meta.textContent = request.kind + ' · ' + request.status + ' · ' + formatDateTime(request.createdAtUtc);
      li.appendChild(meta);
      requests.appendChild(li);
    });
    if (!(detail.linkedRequests || []).length) {
      var noRequests = document.createElement('p');
      noRequests.className = 'panel-note';
      noRequests.textContent = 'لا طلبات مرتبطة.';
      body.appendChild(noRequests);
    } else {
      body.appendChild(requests);
    }
  }

  function timelineKindLabel(kind) {
    var labels = { License: 'ترخيص', Trial: 'تجربة', Assignment: 'تكليف', Archive: 'أرشيف' };
    return labels[kind] || kind;
  }

  function timelineStatusLabel(entry) {
    if (entry.kind === 'License') {
      return entry.status === 'Paid' ? 'اشتراك مدفوع' : entry.status === 'Grant' ? 'منحة تشغيل' : entry.status;
    }
    if (entry.kind === 'Archive') {
      return archiveStatusLabel(entry.status) + (typeof entry.generation === 'number' ? ' (جيل ' + entry.generation + ')' : '');
    }
    return entry.status;
  }

  function openDetails(tenantId, trigger) {
    if (!tenantId) { return; }
    lastDetailTrigger = trigger || null;
    hideError();
    var body = elements['detail-body'];
    body.replaceChildren();
    var loadingText = document.createElement('p');
    loadingText.className = 'status';
    loadingText.setAttribute('aria-live', 'polite');
    loadingText.textContent = 'جارٍ قراءة بطاقة المؤسسة…';
    body.appendChild(loadingText);
    elements['detail-title'].textContent = 'بطاقة المؤسسة';
    if (!elements['detail-dialog'].open) { elements['detail-dialog'].showModal(); }
    elements['detail-close'].focus();

    fetchJson('/api/v1/platform/beneficiaries/' + encodeURIComponent(tenantId)).then(function (detail) {
      renderDetails(detail);
      elements['detail-close'].focus();
    }).catch(function (error) {
      body.replaceChildren();
      var message = document.createElement('p');
      message.className = 'alert-inline';
      message.setAttribute('role', 'alert');
      message.textContent = error.message || 'تعذّرت قراءة بطاقة المؤسسة.';
      body.appendChild(message);
    });
  }

  function resetFilters() {
    state.q = '';
    state.academy = '';
    state.directorate = '';
    state.commune = '';
    state.cycle = '';
    state.activity = '';
    state.archiveStatus = '';
    state.licenseKind = '';
    state.page = 1;
    syncFilterControls();
    document.querySelectorAll('.card[data-activity]').forEach(function (card) {
      card.setAttribute('aria-pressed', String((card.getAttribute('data-activity') || '') === ''));
    });
    loadAll();
  }

  function bindEvents() {
    document.querySelectorAll('.card[data-activity]').forEach(function (card) {
      card.addEventListener('click', function () {
        var value = card.getAttribute('data-activity') || '';
        state.activity = state.activity === value ? '' : value;
        state.page = 1;
        document.querySelectorAll('.card[data-activity]').forEach(function (other) {
          other.setAttribute('aria-pressed', String((other.getAttribute('data-activity') || '') === state.activity));
        });
        loadAll();
      });
    });

    elements['filters'].addEventListener('submit', function (event) {
      event.preventDefault();
      readFiltersFromControls();
      state.page = 1;
      loadAll();
    });

    elements['filter-search'].addEventListener('input', function () {
      var value = elements['filter-search'].value;
      if (searchTimer) { clearTimeout(searchTimer); }
      searchTimer = setTimeout(function () {
        state.q = value.trim();
        state.page = 1;
        loadAll();
      }, 300);
    });

    ['filter-academy', 'filter-directorate', 'filter-commune', 'filter-cycle', 'filter-archive', 'filter-license']
      .forEach(function (id) {
        elements[id].addEventListener('change', function () {
          readFiltersFromControls();
          state.page = 1;
          loadAll();
        });
      });

    elements['clear-filters'].addEventListener('click', resetFilters);
    elements['refresh-button'].addEventListener('click', loadAll);
    elements['retry-button'].addEventListener('click', loadAll);
    elements['prev-page'].addEventListener('click', function () {
      if (state.page > 1) { state.page -= 1; loadAll(); }
    });
    elements['next-page'].addEventListener('click', function () {
      var pages = Math.max(1, Math.ceil(listTotal / PAGE_SIZE));
      if (state.page < pages) { state.page += 1; loadAll(); }
    });
    elements['detail-close'].addEventListener('click', function () {
      elements['detail-dialog'].close();
    });
    elements['detail-dialog'].addEventListener('close', function () {
      if (lastDetailTrigger && document.contains(lastDetailTrigger)) {
        lastDetailTrigger.focus();
      }
      lastDetailTrigger = null;
    });
  }

  function readFiltersFromControls() {
    var previousAcademy = state.academy;
    var previousDirectorate = state.directorate;
    state.q = elements['filter-search'].value.trim();
    state.academy = elements['filter-academy'].value;
    state.directorate = elements['filter-directorate'].value;
    state.commune = elements['filter-commune'].value;
    state.cycle = elements['filter-cycle'].value;
    state.archiveStatus = elements['filter-archive'].value;
    state.licenseKind = elements['filter-license'].value;
    if (state.academy !== previousAcademy) {
      state.directorate = '';
      state.commune = '';
    } else if (state.directorate !== previousDirectorate) {
      state.commune = '';
    }
  }

  bindEvents();
  syncFilterControls();
  loadAll();
}());
