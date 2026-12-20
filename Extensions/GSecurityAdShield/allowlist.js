/**
 * GSecurity Ad Shield - third-party script allowlist.
 *
 * Policy: a script loaded from a different site than the page is blocked unless
 * its host is listed here. Scripts served by the page's own site are never
 * affected. Matching is by request domain, so "jsdelivr.net" also covers
 * "cdn.jsdelivr.net".
 *
 * Selection (sources: HTTP Archive Web Almanac 2024 "Third Parties" chapter,
 * patrickhulce/third-party-web categories, jsDelivr usage ranking):
 *   - public library CDNs, the hosts most sites pull jQuery, Bootstrap, etc. from
 *   - widely used infrastructure: captcha, payments, sign-in, video, maps, fonts
 *   - asset hosts that major sites serve their own bundles from
 * Excluded on purpose: advertising, analytics, tag managers and social tracking
 * widgets (googletagmanager.com, google-analytics.com, connect.facebook.net,
 * doubleclick.net, hotjar.com, ...) even though they are the most common
 * third-party scripts on the web. polyfill.io is excluded (hijacked in 2024).
 *
 * Existing block rules (priority 1 and above in rules.json, threats.json,
 * adlist.json and background.js) are unaffected: the allowlist is applied as an
 * exclusion on one low-priority block rule, never as an allow rule.
 */
const SCRIPT_ALLOWLIST_ENABLED = true;

/**
 * Hosts that rules.json blocks outright at priority 1 but that are on the
 * allowlist. Third-party scripts from these hosts get an allow rule at priority 2
 * so the allowlist actually takes effect. Other resource types stay blocked.
 */
const SCRIPT_ALLOWLIST_OVERRIDE = [
  "cdn.jsdelivr.net",
  "cdn.prod.website-files.com",
];

const SCRIPT_ALLOWLIST = [
  /* Public library CDNs */
  "cdnjs.cloudflare.com",
  "ajax.cloudflare.com",
  "cdn.jsdelivr.net",
  "fastly.jsdelivr.net",
  "gcore.jsdelivr.net",
  "unpkg.com",
  "esm.sh",
  "cdn.skypack.dev",
  "ajax.googleapis.com",
  "code.jquery.com",
  "ajax.aspnetcdn.com",
  "stackpath.bootstrapcdn.com",
  "maxcdn.bootstrapcdn.com",
  "netdna.bootstrapcdn.com",
  "cdn.bootcdn.net",
  "cdn.staticfile.org",
  "cdn.staticfile.net",
  "lib.baomitu.com",
  "cdn.tailwindcss.com",
  "use.fontawesome.com",
  "kit.fontawesome.com",
  "use.typekit.net",
  "cdn.datatables.net",
  "cdn.plot.ly",
  "cdn.ckeditor.com",
  "cdn.tiny.cloud",
  "cdn.quilljs.com",
  "cdn.jsdelivr.net",
  "rawcdn.githack.com",
  "cdn.rawgit.com",
  "vjs.zencdn.net",
  "cdn.shopify.com",

  /* Google infrastructure (not ads or analytics) */
  "gstatic.com",
  "apis.google.com",
  "accounts.google.com",
  "maps.googleapis.com",
  "maps.gstatic.com",
  "translate.googleapis.com",
  "translate.google.com",
  "www.recaptcha.net",
  "recaptcha.net",
  "www.google.com",
  "pay.google.com",
  "storage.googleapis.com",
  "firebaseapp.com",
  "firebaseio.com",
  "gstatic.cn",

  /* Captcha and bot checks */
  "challenges.cloudflare.com",
  "hcaptcha.com",
  "newassets.hcaptcha.com",
  "js.hcaptcha.com",
  "arkoselabs.com",
  "funcaptcha.com",
  "geetest.com",

  /* Payments and identity */
  "js.stripe.com",
  "m.stripe.network",
  "js.braintreegateway.com",
  "assets.braintreegateway.com",
  "paypal.com",
  "paypalobjects.com",
  "checkout.razorpay.com",
  "checkoutshopper-live.adyen.com",
  "checkoutshopper-test.adyen.com",
  "js.squareup.com",
  "web.squarecdn.com",
  "applepay.cdn-apple.com",
  "appleid.cdn-apple.com",
  "login.microsoftonline.com",
  "alcdn.msauth.net",
  "aadcdn.msauth.net",
  "cdn.auth0.com",
  "login.live.com",

  /* Video and audio embeds */
  "youtube.com",
  "youtube-nocookie.com",
  "ytimg.com",
  "player.vimeo.com",
  "f.vimeocdn.com",
  "vimeo.com",
  "w.soundcloud.com",
  "widget.mixcloud.com",
  "open.spotify.com",
  "embed.twitch.tv",
  "player.twitch.tv",
  "twitch.tv",
  "jwpcdn.com",
  "jwplayer.com",
  "players.brightcove.net",
  "bitmovin.com",
  "dailymotion.com",
  "dmcdn.net",
  "fast.wistia.com",
  "fast.wistia.net",

  /* Maps */
  "api.mapbox.com",
  "api.tiles.mapbox.com",
  "cdn.maptiler.com",

  /* Site builders and hosting platforms */
  "s0.wp.com",
  "s1.wp.com",
  "s2.wp.com",
  "c0.wp.com",
  "wp.com",
  "static.parastorage.com",
  "static.wixstatic.com",
  "static1.squarespace.com",
  "assets.squarespace.com",
  "cdn.prod.website-files.com",
  "assets.website-files.com",
  "d3e54v103j8qbb.cloudfront.net",
  "cdn.weebly.com",
  "editmysite.com",
  "websitebuilder.com",

  /* Asset hosts of large sites that serve their own bundles from another domain */
  "fbcdn.net",
  "redditstatic.com",
  "redd.it",
  "redditmedia.com",
  "twimg.com",
  "licdn.com",
  "pinimg.com",
  "discordapp.com",
  "discordapp.net",
  "cdn.discordapp.com",
  "githubassets.com",
  "githubusercontent.com",
  "gitlab-static.net",
  "ssl.microsoft.com",
  "msecnd.net",
  "azureedge.net",
  "microsoft.com",
  "live.com",
  "office.net",
  "officeapps.live.com",
  "sfx.ms",
  "akamaihd.net",
  "steamstatic.com",
  "wikimedia.org",
  "wikipedia.org",
  "stackassets.com",
  "sstatic.net",
  "imgur.com",
  "cloudflare.com",
  "amazon.com",
  "ssl-images-amazon.com",
  "media-amazon.com",
  "ebaystatic.com",
  "ebayimg.com",
  "tiktokcdn.com",
  "tiktokcdn-us.com",
  "ibytedtos.com",
  "byteoversea.com",
  "yastatic.net",
  "vk.com",
  "userapi.com",
  "vkuseraudio.net",
  "bdstatic.com",
  "alicdn.com",
  "aliyuncs.com",
  "qpic.cn",
  "gtimg.com",
  "gtimg.cn",
  "qq.com",

  /* Widely used front-end services */
  "cdn.jsdelivr.net",
  "cdn.algolia.net",
  "algolia.net",
  "algolianet.com",
  "cdn.embedly.com",
  "cdn.syndication.twimg.com",
  "unpkg.com",
  "polyfill-fastly.io",
  "cdn.ampproject.org",
  "ampproject.org",
];
