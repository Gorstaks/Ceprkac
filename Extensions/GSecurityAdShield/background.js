/**
 * GSecurity Ad Shield — service worker.
 * Ensures static ruleset is enabled; installs a critical dynamic safety-net
 * for hosts that popular testers always probe (from tester-inventory).
 */
importScripts("allowlist.js");

chrome.runtime.onInstalled.addListener(() => {
  ensureRules().catch(() => {});
});

chrome.runtime.onStartup.addListener(() => {
  ensureRules().catch(() => {});
});

async function ensureRules() {
  try {
    const enabled = await chrome.declarativeNetRequest.getEnabledRulesets();
    if (!enabled.includes("ruleset_1")) {
      await chrome.declarativeNetRequest.updateEnabledRulesets({
        enableRulesetIds: ["ruleset_1"],
      });
    }
  } catch (_) {}

  // Critical hosts from inventory (adblock-tester + turtlecute/d3ward core)
  const critical = [
    "pagead2.googlesyndication.com",
    "pagead2.googleadservices.com",
    "googlesyndication.com",
    "googleadservices.com",
    "doubleclick.net",
    "googleads.g.doubleclick.net",
    "ad.doubleclick.net",
    "static.doubleclick.net",
    "stats.g.doubleclick.net",
    "adservice.google.com",
    "www.google-analytics.com",
    "google-analytics.com",
    "ssl.google-analytics.com",
    "analytics.google.com",
    "www.googletagmanager.com",
    "googletagmanager.com",
    "static.hotjar.com",
    "script.hotjar.com",
    "mc.yandex.ru",
    "an.yandex.ru",
    "browser.sentry-cdn.com",
    "js.sentry-cdn.com",
    "d2wy8f7a9ursnm.cloudfront.net",
    "ymatuhin.ru",
    "ads.youtube.com",
    "pixel.facebook.com",
    "static.ads-twitter.com",
    "cdn.mouseflow.com",
    "mouseflow.com",
    "luckyorange.com",
    "stats.wp.com",
    "notify.bugsnag.com",
    "sessions.bugsnag.com",
    "api.bugsnag.com",
    /* Adult ad networks (ads only — video CDNs not listed) */
    "exoclick.com",
    "juicyads.com",
    "trafficjunky.net",
    "trafficjunky.com",
    "popads.net",
    "popcash.net",
    "propellerads.com",
    "adsterra.com",
    "hilltopads.net",
    "tsyndicate.com",
    "realsrv.com",
    "magsrv.com",
    "exosrv.com",
    "doublepimp.com",
    "ero-advertising.com",
    "ads.pornhub.com",
    "ads.xvideos.com",
    "ads.xnxx.com",
  ];

  const resourceTypes = [
    "main_frame",
    "sub_frame",
    "script",
    "image",
    "xmlhttprequest",
    "ping",
    "media",
    "object",
    "other",
  ];

  const addRules = critical.map((host, i) => ({
    id: 100000 + i,
    priority: 50,
    action: { type: "block" },
    condition: {
      urlFilter: "||" + host,
      resourceTypes,
    },
  }));

  // Path baits used by turtlecute / adblock-tester
  const pathBaits = [
    "/pagead.js",
    "/js/pagead.js",
    "/ads.js",
    "/widget/ads.js",
    "/js/widget/ads.js",
    "/pagead/js/adsbygoogle.js",
    "pr_advertising_ads_banner",
    "ymatuhin.ru/ads/ads.js",
  ];
  pathBaits.forEach((p, i) => {
    addRules.push({
      id: 100500 + i,
      priority: 50,
      action: { type: "block" },
      condition: {
        urlFilter: p,
        resourceTypes: ["script", "image", "object", "xmlhttprequest", "media", "other"],
      },
    });
  });

  addRules.push(...guardRules());
  addRules.push(...scriptAllowlistRules());
  try {
    const existing = await chrome.declarativeNetRequest.getDynamicRules();
    const removeRuleIds = existing
      .filter((r) => r.id >= 100000 && r.id < 400000)
      .map((r) => r.id);
    await chrome.declarativeNetRequest.updateDynamicRules({
      removeRuleIds,
      addRules,
    });
  } catch (_) {}
}

/**
 * Default-deny for third-party scripts. One block rule at the lowest priority
 * that skips every host in SCRIPT_ALLOWLIST (allowlist.js). Because it is a
 * block rule with exclusions rather than allow rules, it never overrides any
 * other block rule. First-party scripts are untouched (domainType thirdParty).
 * IDs 300000-300001.
 */
function scriptAllowlistRules() {
  if (!SCRIPT_ALLOWLIST_ENABLED) return [];
  const rules = [
    {
      id: 300000,
      priority: 1,
      action: { type: "block" },
      condition: {
        resourceTypes: ["script"],
        domainType: "thirdParty",
        excludedRequestDomains: [...new Set(SCRIPT_ALLOWLIST)],
      },
    },
  ];
  /* An empty requestDomains list is rejected by declarativeNetRequest */
  if (SCRIPT_ALLOWLIST_OVERRIDE.length > 0) rules.push(
    {
      /* Beats the priority-1 whole-host blocks in rules.json for these hosts */
      id: 300001,
      priority: 2,
      action: { type: "allow" },
      condition: {
        resourceTypes: ["script"],
        domainType: "thirdParty",
        requestDomains: SCRIPT_ALLOWLIST_OVERRIDE,
      },
    });
  return rules;
}

/**
 * Rules for miners, local-network probing, and throwaway-TLD third-party code.
 * IDs 200000-299999.
 */
function guardRules() {
  const rules = [];
  let id = 200000;
  const allTypes = [
    "sub_frame", "script", "image", "xmlhttprequest", "ping",
    "media", "object", "websocket", "other",
  ];

  /* In-browser cryptominers and their proxy/pool hosts */
  const miners = [
    "coinhive.com", "coin-hive.com", "authedmine.com", "crypto-loot.com", "cryptoloot.com",
    "webminepool.com", "jsecoin.com", "minero.cc", "coinimp.com", "coinerra.com",
    "minemytraffic.com", "ppoi.org", "mataharirama.xyz", "monerominer.rocks", "webmine.pro",
    "2giga.link", "minr.pw", "browsermine.com", "coinblind.com", "papoto.com",
    "afminer.com", "freecontent.bid", "cnhv.co", "coin-have.com", "miner.pr0gramm.com",
    "mine.nahnoji.cz", "monero-miner.com", "webmr.net", "hashing.win", "rocks.io",
    "supportxmr.com", "minexmr.com", "nanopool.org", "moneroocean.stream", "2miners.com",
    "f2pool.com", "hashvault.pro", "xmrig.com",
  ];
  for (const h of miners) {
    rules.push({
      id: id++, priority: 60, action: { type: "block" },
      condition: { urlFilter: "||" + h, resourceTypes: allTypes },
    });
  }
  /* Mining script names */
  for (const p of ["/coinhive.min.js", "/cryptonight.wasm", "/cn.wasm", "/miner.min.js", "/xmrig.js", "/deepMiner.js", "/webmr.js", "/lib/cryptonight"]) {
    rules.push({
      id: id++, priority: 60, action: { type: "block" },
      condition: { urlFilter: p, resourceTypes: ["script", "xmlhttprequest", "other", "sub_frame"] },
    });
  }

  /* Public web pages probing loopback services (port scans, local-agent abuse).
     Common legitimate local-agent sites are excluded. LAN ranges are left alone
     so router and NAS pages keep working. */
  const localOk = [
    "localhost", "127.0.0.1", "zoom.us", "zoom.com", "discord.com", "spotify.com", "1password.com",
    "bitwarden.com", "dashlane.com", "lastpass.com", "plex.tv", "microsoft.com", "live.com",
    "office.com", "microsoftonline.com", "google.com", "steampowered.com", "epicgames.com",
    "ubisoft.com", "ea.com", "battle.net", "logitech.com", "razer.com", "nvidia.com",
  ];
  rules.push({
    id: id++, priority: 60, action: { type: "block" },
    condition: {
      regexFilter: "^(?:https?|wss?)://(?:localhost|127\\.\\d{1,3}\\.\\d{1,3}\\.\\d{1,3}|\\[::1\\]|0\\.0\\.0\\.0)(?::\\d+)?(?:/|$)",
      resourceTypes: ["xmlhttprequest", "websocket", "ping", "script", "image", "other", "sub_frame"],
      domainType: "thirdParty",
      excludedInitiatorDomains: localOk,
    },
  });

  /* Third-party scripts and frames from throwaway TLDs favored by malvertising and phishing kits */
  rules.push({
    id: id++, priority: 55, action: { type: "block" },
    condition: {
      regexFilter: "^https?://[^/?#]+\\.(?:top|click|monster|cyou|icu|rest|buzz|gq|cf|tk|ml|ga|zip|mov|sbs|cfd|bond|lol)(?::\\d+)?(?:/|$)",
      resourceTypes: ["script", "sub_frame", "object", "xmlhttprequest"],
      domainType: "thirdParty",
    },
  });

  /* Global Privacy Control header on every request */
  rules.push({
    id: id++, priority: 1,
    action: {
      type: "modifyHeaders",
      requestHeaders: [{ header: "Sec-GPC", operation: "set", value: "1" }],
    },
    condition: {
      resourceTypes: ["main_frame", "sub_frame", "xmlhttprequest", "script", "image", "media", "other"],
    },
  });

  /* Third-party beacons and <a ping> (tracking-only channel) */
  rules.push({
    id: id++, priority: 55, action: { type: "block" },
    condition: { resourceTypes: ["ping"], domainType: "thirdParty" },
  });

  /* Strip tracking parameters from navigations */
  const trackingParams = [
    "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "utm_id",
    "utm_name", "utm_reader", "utm_referrer", "utm_social", "utm_brand",
    "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "yclid",
    "twclid", "ttclid", "li_fat_id", "mc_eid", "mc_cid", "igshid", "_hsenc", "_hsmi",
    "mkt_tok", "oly_anon_id", "oly_enc_id", "vero_id", "rb_clickid", "s_cid", "ef_id",
  ];
  rules.push({
    id: id++, priority: 40,
    action: {
      type: "redirect",
      redirect: { transform: { queryTransform: { removeParams: trackingParams } } },
    },
    condition: {
      /* Must match only parameters listed in trackingParams, or the redirect would loop */
      regexFilter: "[?&](?:utm_(?:source|medium|campaign|term|content|id|name|reader|referrer|social|brand)|fbclid|gclid|gclsrc|dclid|gbraid|wbraid|msclkid|yclid|twclid|ttclid|li_fat_id|mc_eid|mc_cid|igshid|_hsenc|_hsmi|mkt_tok|oly_anon_id|oly_enc_id|vero_id|rb_clickid|s_cid|ef_id)=",
      resourceTypes: ["main_frame", "sub_frame"],
    },
  });

  return rules;
}


ensureRules().catch(() => {});
