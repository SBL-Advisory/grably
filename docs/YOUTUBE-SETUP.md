# Setting up YouTube sign-in

Grably goes live on YouTube by signing in with Google, the way Zoom does: the browser opens Google's page, the user picks the account and channel, and Grably then creates each broadcast through the YouTube Live Streaming API. For that, Grably needs its own **OAuth client** from a Google Cloud project. The client's id and secret are not in this repository. Builds without them offer only the stream key (Settings > Live streaming).

This is done once, by whoever publishes Grably.

## 1. Create the project and turn on the API

1. Open the [Google Cloud console](https://console.cloud.google.com/) with the Google account that should own Grably's client (a company account is better than a personal one).
2. Create a project, for example "Grably".
3. In **APIs & Services > Library**, find **YouTube Data API v3** and click **Enable**.

## 2. The consent screen

In **APIs & Services > OAuth consent screen** (shown as "Google Auth Platform" in newer consoles):

1. **Branding:** app name "Grably", a support email, the logo (`assets/brand/grably-app-icon-512.png`), and these links (they are on SBL's website, from the `sbl-advisory` repository's `src/content/en/legal.ts`):
   - Home page: `https://sbladvisory.com/work/grably`
   - Privacy policy: `https://sbladvisory.com/work/grably/privacy`
   - Terms of service: `https://sbladvisory.com/work/grably/terms`
   - Authorized domain: `sbladvisory.com`, which must be verified in [Google Search Console](https://search.google.com/search-console) by an owner of the Cloud project
2. **Audience:** External.
3. **Data access:** add the scope `https://www.googleapis.com/auth/youtube` ("Manage your YouTube account"). Grably asks for nothing else.
4. **Test users:** while the app is in Testing, add the Google accounts that may sign in (at most 100). Others see "Access blocked".

## 3. The client

1. **APIs & Services > Credentials > Create credentials > OAuth client ID**.
2. Application type: **Desktop app**. Name: "Grably".
3. Copy the **Client ID** and **Client secret**. Grably's sign-in uses a loopback address (`http://127.0.0.1:<port>/`), which desktop clients allow without listing any redirect address.

## 4. Give the client to the build

**On a developer PC:** copy `build/youtube-oauth.props.example` to `build/youtube-oauth.props` and fill in both values. Git ignores that file; never commit it. Rebuild, and Settings > Live streaming shows "How to go live".

**For releases:** in the GitHub repository, **Settings > Secrets and variables > Actions**, add the repository secrets `GRABLY_YOUTUBE_CLIENT_ID` and `GRABLY_YOUTUBE_CLIENT_SECRET`. The release workflow passes them to the build. A release built without them still works, with the stream key only.

Check it with a real channel (opens the browser, makes a private broadcast, streams a test pattern for a minute, ends it and signs out):

```
$env:GrablyYouTubeClientId = '<client id>'; $env:GrablyYouTubeClientSecret = '<client secret>'
grably-dev youtube-test --real
```

## 5. Before a wide release

- **Verification.** While the app is in Testing, only the test users can sign in, and Google shows an "unverified app" warning. The `youtube` scope is a *sensitive* scope, so publishing the app to everyone needs Google's verification: the consent screen's links on the verified domain (section 2), the privacy policy, a short video of the sign-in and of what Grably does with the access, and a few days to weeks of review.
- **Quota.** A project gets 10,000 API units a day, shared by everyone who uses Grably's client. Going live costs about 115 units, each minute live 1, and ending about 51, so an hour-long stream is about 230 and about 40 fit in a day. Ask for more in **APIs & Services > YouTube Data API v3 > Quotas** (Google's YouTube API audit form) before many people use it.
- **Refresh tokens in Testing expire after 7 days.** Testers then see "The YouTube sign-in has expired" and sign in again. Once the app is published, they last until the user removes Grably's access or it goes unused for six months.

## What Grably does with the access

For the verification form. The privacy policy on sbladvisory.com says the same, so when Grably starts using the access in a new way, update that page before the release:

- Grably reads the channel's id and name, to show which channel it goes live on.
- It creates one reusable live stream named "Grably" and, each time the user goes live, one broadcast with the title and privacy the user chose, bound to that stream. It reads the broadcast's status while live, and completes it (or deletes it, if it never went live) when the user ends the stream.
- It does nothing else with the account: no uploads, comments, playlists or analytics.
- The refresh token is stored only on the user's PC, encrypted for their Windows account (DPAPI). It is never sent anywhere but Google, never written to settings or logs, and Sign out in Grably revokes it at Google.
