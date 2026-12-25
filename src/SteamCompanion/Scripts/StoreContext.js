function () {
    'use strict';

    // Steam's store page loads Prototype.js, which replaces several Array and
    // NodeList iteration helpers. Use plain loops so our probe keeps working
    // regardless of what page libraries patch on the prototypes.
    function collectInputValues(name) {
        var nodes = document.querySelectorAll('.game_area_purchase_game input[name="' + name + '"]');
        var seen = {};
        var result = [];
        for (var i = 0; i < nodes.length; i++) {
            var value = String(nodes[i].value || '');
            if (/^\d+$/.test(value) && !Object.prototype.hasOwnProperty.call(seen, value)) {
                seen[value] = true;
                result.push(value);
            }
        }
        return result;
    }

    var countryMatch = document.cookie.match(/(?:^|;\s*)steamCountry=([a-zA-Z]{2})/);
    var country = (countryMatch && countryMatch[1] ? countryMatch[1] : 'cn').toLowerCase();
    var boxNodes = document.querySelectorAll('.steam-companion-lowest[data-steam-companion]');
    var boxes = [];
    for (var i = 0; i < boxNodes.length; i++) {
        boxes.push(String(boxNodes[i].getAttribute('data-entry') || ''));
    }

    return {
        href: location.href,
        title: document.title || '',
        ready: document.readyState,
        country: country,
        subs: collectInputValues('subid'),
        bundles: collectInputValues('bundleid'),
        boxes: boxes
    };
}
