// Many media servers only answer requests that name the site the video is on, as the site's own player
// does. These session rules cover requests started by this extension from one place (a tab, or tabId -1
// for the popup) and nothing else. They send only the site's origin, which is what browsers send across
// sites, and are removed when that page is done.

export async function setReferer(ruleId, referrer, tabId, hosts) {
  const rules = chrome.declarativeNetRequest;
  if (!rules?.updateSessionRules || !/^https?:/.test(referrer || '')) return;
  const condition = { initiatorDomains: [location.hostname], tabIds: [tabId], resourceTypes: ['xmlhttprequest'] };
  if (hosts) condition.requestDomains = hosts;
  await rules.updateSessionRules({
    removeRuleIds: [ruleId],
    addRules: [{
      id: ruleId,
      condition,
      action: {
        type: 'modifyHeaders',
        requestHeaders: [{ header: 'referer', operation: 'set', value: `${new URL(referrer).origin}/` }]
      }
    }]
  }).catch((error) => console.warn('Referer rule not set:', error));
}

export async function clearReferer(ruleIds) {
  await chrome.declarativeNetRequest?.updateSessionRules?.({ removeRuleIds: ruleIds }).catch(() => {});
}
