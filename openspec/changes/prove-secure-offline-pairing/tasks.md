## 1. Trust and consent
- [ ] Agree on a phone trust model with the owner, document user-visible setup/removal and obtain a security review.
- [ ] Implement a selected private adapter, one peer, expiring single-use invitations and two-sided consent; fail closed otherwise.
- [ ] Demonstrate that an unverified or third device, a canceled invite, and a replay cannot obtain content.

## 2. Physical proof
- [ ] With no prior visit, WAN disconnected and mobile data off, pair and exchange synthetic text in both directions.
- [ ] Record exact commit, Windows version, phone/browser versions and pass/fail per platform; never include live invites, names or payloads.
