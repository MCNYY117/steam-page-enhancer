function () {
    'use strict';

    var result = {
        state: 'waiting',
        title: document.title || '',
        href: location.href,
        hasPlayer: !!window.g_HighlightPlayer
    };

    if (typeof window.onYouTubeIframeAPIReady !== 'function') {
        return result;
    }

    if (window.g_HighlightPlayer) {
        result.state = 'already-initialized';
        return result;
    }

    if (window.__steamCompanionWorkshopFix && window.__steamCompanionWorkshopFix.called) {
        result.state = 'already-called';
        return result;
    }

    try {
        // This is the same public Steam initializer used by the community's
        // original Workshop image-repair userscript. Steam's gallery normally
        // waits for YouTube's iframe API callback, which may be unavailable.
        window.onYouTubeIframeAPIReady();
        window.__steamCompanionWorkshopFix = { called: true, at: Date.now() };
        result.state = 'called';
        result.hasPlayer = !!window.g_HighlightPlayer;
    } catch (error) {
        result.state = 'error';
        result.message = String((error && error.message) || error);
    }

    return result;
}
