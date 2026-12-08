# DivineVpn v1.2.2

### Windows connection no longer drops immediately after connect

- **Fixed desktop health checks aborting a live tunnel**
  - The Clash delay probe is allowed to finish (the HTTP client no longer cancels a 5s sing-box test at 4s).
  - The first post-connect probe is retried once before failover, matching Android.
  - A stopped sing-box process from the previous attempt no longer counts as an unexpected exit of the new tunnel.

- **Version 1.2.2** across Windows, Linux, and Android (`versionCode` 10202).
