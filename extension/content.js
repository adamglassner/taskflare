// Tells the extension which ServiceNow this is when you open it (and nudges a sync). Reads nothing on the page.
chrome.runtime.sendMessage({ type: "seen-instance", origin: location.origin }).catch(() => {});
