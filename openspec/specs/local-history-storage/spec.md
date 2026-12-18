# local-history-storage Specification

## Purpose
Retain a bounded record of completed transfers and local desktop preferences without a service or account.

## Requirements
### Requirement: Bounded private metadata
The desktop history store SHALL retain at most one hundred entries under the current user's application-data directory. Saving or removing history SHALL not modify the underlying contents of transferred files. It SHALL not contain credentials, invite links, or keys.

#### Scenario: Save and remove local history
- **WHEN** a completed transfer is recorded and that entry is later removed
- **THEN** the local history survives restart before removal and the file on disk survives removal

#### Scenario: Interrupted writes
- **WHEN** separate app instances write to history concurrently or a previous history document is not readable
- **THEN** supported writes serialize and use atomic replacement; a malformed document is not silently erased by appending

### Requirement: Local preferences
The desktop settings store SHALL retain theme and future file consent preferences independently of the peer or transfer data. Saving settings SHALL not alter any offered transfer or create a destination directory.

#### Scenario: Restart with saved preferences
- **WHEN** a user saves consent and theme preferences then relaunches
- **THEN** the settings can be read without contacting any external service
