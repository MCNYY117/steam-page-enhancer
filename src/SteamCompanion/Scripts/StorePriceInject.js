function (prices) {
    'use strict';

    // Do not use Array.prototype.forEach/map here: Steam's Prototype.js patches
    // those helpers and can break when invoked on a NodeList.
    var oldNodes = document.querySelectorAll('.steam-companion-lowest[data-steam-companion]');
    for (var oldIndex = 0; oldIndex < oldNodes.length; oldIndex++) {
        var oldNode = oldNodes[oldIndex];
        if (oldNode.parentNode) {
            oldNode.parentNode.removeChild(oldNode);
        }
    }

    var symbols = {
        CNY: '¥', USD: '$', HKD: 'HK$', TWD: 'NT$', JPY: '¥', KRW: '₩', SGD: 'S$',
        EUR: '€', GBP: '£', RUB: '₽', AUD: 'A$', CAD: 'CDN$', BRL: 'R$'
    };

    function formatMoney(money) {
        if (!money) {
            return '—';
        }
        var amount = Number(money.amount);
        if (!isFinite(amount)) {
            return '—';
        }
        if (amount <= 0) {
            return '免费';
        }
        var symbol = symbols[money.currency] || ((money.currency || '') + ' ');
        return symbol + ' ' + amount.toFixed(2);
    }

    function formatDate(timestamp) {
        var date = new Date(timestamp);
        if (isNaN(date.getTime())) {
            return '';
        }
        return date.toLocaleDateString('zh-CN', { year: 'numeric', month: 'long', day: 'numeric' });
    }

    function makeLink(url, text) {
        if (!url || !/^https?:\/\//i.test(url)) {
            return null;
        }
        var link = document.createElement('a');
        link.href = url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.textContent = text;
        link.style.color = '#66c0f4';
        link.style.textDecoration = 'none';
        link.style.whiteSpace = 'nowrap';
        link.addEventListener('mouseover', function () { link.style.textDecoration = 'underline'; });
        link.addEventListener('mouseout', function () { link.style.textDecoration = 'none'; });
        return link;
    }

    function appendText(parent, text, color, bold) {
        var span = document.createElement('span');
        span.textContent = text;
        if (color) {
            span.style.color = color;
        }
        if (bold) {
            span.style.fontWeight = '600';
        }
        parent.appendChild(span);
        return span;
    }

    function buildBox(entry, entryKey) {
        var box = document.createElement('div');
        box.className = 'steam-companion-lowest';
        box.setAttribute('data-steam-companion', '1');
        box.setAttribute('data-entry', entryKey);
        box.style.cssText = [
            'box-sizing:border-box',
            'margin:12px 16px 16px',
            'padding:12px 14px',
            'border:1px solid rgba(102,192,244,.24)',
            'border-left:3px solid #66c0f4',
            'border-radius:6px',
            'background:rgba(10,23,33,.78)',
            'color:#c7d5e0',
            'font-family:"Microsoft YaHei UI","Segoe UI",Arial,sans-serif',
            'font-size:13px',
            'line-height:1.75',
            'text-align:left',
            'letter-spacing:normal',
            'text-shadow:none'
        ].join(';');

        var lowest = entry && entry.lowest;
        var current = entry && entry.current;
        var urls = (entry && entry.urls) || {};

        var firstLine = document.createElement('div');
        appendText(firstLine, 'Steam 历史最低：', '#91a8b9', false);
        appendText(firstLine, lowest ? formatMoney(lowest.price) : '暂无记录', '#7be2c1', true);
        if (lowest && lowest.cut > 0) {
            appendText(firstLine, '  -' + lowest.cut + '%', '#7be2c1', true);
        }
        if (lowest && lowest.timestamp) {
            appendText(firstLine, '  ·  ' + formatDate(lowest.timestamp), '#91a8b9', false);
        }
        var historyLink = makeLink(urls.history, '查看价格历史 ↗');
        if (historyLink) {
            appendText(firstLine, '   ', null, false);
            firstLine.appendChild(historyLink);
        }
        box.appendChild(firstLine);

        var secondLine = document.createElement('div');
        appendText(secondLine, '当前 Steam 价格：', '#91a8b9', false);
        appendText(secondLine, current ? formatMoney(current.price) : '暂无报价', '#f2faff', true);
        if (current && current.cut > 0) {
            appendText(secondLine, '  -' + current.cut + '%', '#f2faff', true);
        }
        if (current) {
            appendText(secondLine, '  ·  ', '#91a8b9', false);
            var currentAmount = Number(current.price && current.price.amount);
            var lowestAmount = lowest ? Number(lowest.price && lowest.price.amount) : NaN;
            var verdict = currentAmount <= 0
                ? '当前免费'
                : (!lowest || !isFinite(lowestAmount)
                    ? '暂无史低记录'
                    : (currentAmount <= lowestAmount ? '当前为历史最低价' : '当前还没到史低'));
            appendText(secondLine, verdict, currentAmount > 0 && lowestAmount >= currentAmount ? '#7be2c1' : '#f1b960', true);
        }
        if (entry && Number(entry.bundled) > 0) {
            appendText(secondLine, '  ·  曾进包 ' + Number(entry.bundled) + ' 次', '#91a8b9', false);
        }
        box.appendChild(secondLine);
        return box;
    }

    var inputs = document.querySelectorAll('.game_area_purchase_game input[name="subid"], .game_area_purchase_game input[name="bundleid"]');
    var handledWrappers = [];
    var inserted = 0;
    for (var i = 0; i < inputs.length; i++) {
        var input = inputs[i];
        var id = String(input.value || '');
        if (!/^\d+$/.test(id)) {
            continue;
        }
        var kind = input.name === 'subid' ? 'sub' : 'bundle';
        var key = kind + '/' + id;
        if (!prices[key]) {
            continue;
        }
        var wrapper = input.closest ? input.closest('.game_area_purchase_game') : null;
        if (!wrapper || handledWrappers.indexOf(wrapper) >= 0) {
            continue;
        }
        handledWrappers.push(wrapper);
        wrapper.appendChild(buildBox(prices[key], key));
        inserted++;
    }

    window.__steamCompanionPriceInjected = { inserted: inserted, at: Date.now() };
    var available = 0;
    for (var entryKey in prices) {
        if (Object.prototype.hasOwnProperty.call(prices, entryKey)) {
            available++;
        }
    }
    return { inserted: inserted, available: available };
}
