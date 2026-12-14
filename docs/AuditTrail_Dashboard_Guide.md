# Dashboard Integration Guide — Audit trail (سجل التغييرات)

**Date:** December 14, 2026
**Backend branch:** `feature/audit-trail` (on top of `main`)
**Audience:** Dashboard (web) developers

**Release plan:** the branch is pushed but **will not be merged to `main` until the desktop and dashboard screens are ready**. Until then these endpoints exist only on `feature/audit-trail`, not on servers running `main`. Build and test against a backend running that branch, and tell the backend team when your part is ready. The desktop team has its own guide.

**To run it locally:** `git fetch && git switch feature/audit-trail`, then start the API as usual. The one database migration applies itself on startup, so use a development database.

**Compatibility:** every change is additive. No field was removed, renamed or retyped, and no route changed. The current dashboard keeps working against this backend.

**Business request:** when a user changes, adds, uploads or deletes anything on a building, apartment, person or claim, show what changed, the old value, the new value, when, and who did it.

---

## 1. What to build

| Part | Needed? |
|---|---|
| Existing audit screens: show the Arabic display values (section 2) | Yes, small |
| Existing audit screens: names for the new entity types (section 2) | Yes, small |
| A "سجل التغييرات" tab on building, unit, person and claim pages (sections 3–4) | Optional; the existing audit screens already show the changes |

---

## 2. Existing audit screens

`GET /api/v1/audit`, `/audit/security`, `/audit/stats` and `/audit/entity/{type}/{id}` keep their shape. What is different:

- **Old entries that looked empty now show their changes.** Unit edits, document uploads and deletes returned an empty `changes` list although the values were stored.
- **Two new fields on every item in `changes`:** `oldDisplay` and `newDisplay`. Use them first in the detail dialog, for example `c.oldDisplay ?? formatValue(...)`. This replaces English codes such as `Occupied` with `مشغول`.
- **New `entityType` values:** `BuildingDocument` and `PersonPropertyRelation`. The Arabic names are in section 5.
- **An action you will see more often:** `81 DataRestored`.
- **More entries than before.** Person edits, imported records and records deleted together with a building are now logged individually.

For the history of one record, use the endpoints below rather than `/audit/entity/{type}/{id}`: they include the record's documents and are paged.

---

## 3. Record history endpoints

```
GET /api/v1/Buildings/{id}/history
GET /api/v1/PropertyUnits/{id}/history
GET /api/v1/Persons/{id}/history
GET /api/v1/Claims/{id}/history
```

`{id}` is the record's GUID. All four take the same parameters and return the same shape, newest first.

| Parameter | Default | Meaning |
|---|---|---|
| `pageNumber` | 1 | |
| `pageSize` | 50 | 1–100 |
| `includeRelated` | `true` | Also return changes of the documents and relations that belong to the record. `false` = the record's own fields only |
| `fromDate`, `toDate` | — | UTC, e.g. `2026-12-01T00:00:00Z` |

With `includeRelated=true`:

| History of | Also contains |
|---|---|
| Building | building documents |
| Property unit | households, person relations, and the documents attached to those relations |
| Person | identification documents, property relations, and the documents attached to those relations |
| Claim | the claimant's relation to the unit, and the claim's documents |

### Response

```json
{
  "items": [
    {
      "id": "…",
      "timestamp": "2026-12-14T12:07:40.51Z",
      "actionType": 2,
      "actionTypeName": "Update",
      "actionTypeNameAr": "تعديل",
      "description": "Updated claim CLM-2026-000000227. Reason: …",
      "userId": "…",
      "username": "admin",
      "userFullName": "المسؤول الرئيسي",
      "userRole": "Administrator",
      "entityType": "Claim",
      "entityId": "…",
      "entityIdentifier": "CLM-2026-000000227",
      "isRelatedRecord": false,
      "cause": null,
      "importPackageNumber": null,
      "sourceApplication": "Desktop",
      "correlationId": "…",
      "changes": [
        {
          "field": "ClaimType",
          "oldValue": "OwnershipClaim",
          "newValue": "OccupancyClaim",
          "oldDisplay": "مطالبة ملكية",
          "newDisplay": "مطالبة إشغال",
          "type": "string"
        },
        { "field": "OwnershipShare", "oldValue": 1200, "newValue": 600, "oldDisplay": null, "newDisplay": null, "type": "number" }
      ]
    }
  ],
  "pageNumber": 1, "pageSize": 50, "totalCount": 8, "totalPages": 1
}
```

### Errors

| Status | When |
|---|---|
| 400 | `fromDate` is later than `toDate` |
| 403 | The user may not see this record (see "Who sees what") |
| 404 | No such record. A **deleted** record is found and keeps its history |

---

## 4. How to show an entry

**Value to show:** `display ?? value`. Use `oldDisplay`/`newDisplay` when present (Arabic vocabulary label, person's name, unit number, claim number…), otherwise format `oldValue`/`newValue` by `type`. Show `—` for null.

**By action:**

| `actionType` | Old column | New column |
|---|---|---|
| 1 Create | empty | every filled field |
| 2 Update (and the other actions on an existing record) | old value | new value |
| 3 Delete | last known values | empty |
| 81 DataRestored | empty | the restored values |

**Title:** build the Arabic sentence from the fields, not from `description` (English): `{actionTypeNameAr} {Arabic name of entityType} «{entityIdentifier}» — {userFullName}`.

**`cause`:**

| Value | Suggested text |
|---|---|
| `PackageImport` | `استيراد من الحزمة {importPackageNumber}` |
| `BulkImport` | `استيراد جماعي` |
| `DuplicateMerge` | `دمج سجلات مكررة` |
| `null` | manual edit, show nothing |

For an import, the user shown is the one who committed the package, not the field collector.

**`correlationId`:** entries of one user action share it. One click can write several entries (uploading a deed writes the document, its link, and "has documents" on the relation); group them if you want one line per action.

**An entry can have an empty `changes` list** (a few entries from before this release have no stored values). Show the title only.

---

## 5. Arabic names

Field names are yours to translate, as today. If a field is missing from your map, show the raw name rather than hiding the row.

| `entityType` | Arabic |
|---|---|
| Building | بناء |
| BuildingDocument | وثيقة بناء |
| PropertyUnit | وحدة عقارية |
| Household | أسرة |
| Person | شخص |
| IdentificationDocument | وثيقة إثبات شخصية |
| PersonPropertyRelation | علاقة شخص بوحدة عقارية |
| Claim | مطالبة |
| Evidence | وثيقة داعمة |
| EvidenceRelation | ربط وثيقة |

Fields that can appear:

- **Building** — `BuildingId` `GovernorateCode` `DistrictCode` `SubDistrictCode` `CommunityCode` `NeighborhoodCode` `BuildingNumber` `GovernorateName` `DistrictName` `SubDistrictName` `CommunityName` `NeighborhoodName` `BuildingType` `Status` `NumberOfPropertyUnits` `NumberOfApartments` `NumberOfShops` `BuildingGeometry` (WKT text — show "تم تعديل الموقع على الخريطة" rather than the value) `Latitude` `Longitude` `Notes` `IsAssigned` `IsLocked`
- **PropertyUnit** — `BuildingId` `UnitIdentifier` `OriginalUnitIdentifier` `FloorNumber` `UnitType` `Status` `AreaSquareMeters` `NumberOfRooms` `Description`
- **Household** — `PropertyUnitId` `HouseholdSize` `MaleCount` `FemaleCount` `AdultCount` `ChildCount` `ElderlyCount` `DisabledCount` `OccupancyNature` `OccupancyStartDate` `Notes` `IsEmptyProperty` `EmptyPropertyJustification`
- **Person** — `FamilyNameArabic` `FirstNameArabic` `FatherNameArabic` `MotherNameArabic` `NationalId` `PreservedNationalId` `DateOfBirth` `Email` `MobileNumber` `PhoneNumber` `Gender` `Nationality` `IsContactPerson` `HouseholdId` `RelationshipToHead`
- **PersonPropertyRelation** — `PersonId` `PropertyUnitId` `SurveyId` `CaseId` `RelationType` `OccupancyType` `HasEvidence` `OwnershipShare` `ContractDetails` `Notes` `IsActive`
- **Claim** — `ClaimNumber` `PropertyUnitId` `PrimaryClaimantId` `OriginatingSurveyId` `CaseId` `ClaimType` `ClaimSource` `CaseStatus` `SubmittedDate` `SubmittedByUserId` `TenureContractType` `OwnershipShare` `ClaimDescription`
- **Evidence, IdentificationDocument, BuildingDocument** — `EvidenceType` / `DocumentType` `Description` `OriginalFileName` `FileSizeBytes` `MimeType` `DocumentIssuedDate` `DocumentExpiryDate` `IssuingAuthority` `DocumentReferenceNumber` `Notes` `VersionNumber` `PreviousVersionId` `IsCurrentVersion` `ClaimId` `PersonId` `BuildingId`
- **EvidenceRelation** — `EvidenceId` `PersonPropertyRelationId` `LinkReason` `IsActive`

---

## 6. Who sees what

No new permission and no new login is needed.

| Role | Building / unit history | Person / claim history | Full system log (`/api/v1/audit`) |
|---|---|---|---|
| Administrator, Data Manager, Analyst | all | all | yes |
| Field Supervisor | all | all | no |
| Office Clerk (Desk Officer) | all; relations and documents of other clerks' surveys are left out | **own surveys only**, otherwise 403 | no |

On 403, hide the panel or show "لا تملك صلاحية عرض سجل هذا العنصر".

---

## 7. Limits

- Changes that were never logged before this release (notably person edits from the person screen) cannot be recovered.
- Importing writes one "created" entry per record.

## 8. Test checklist

1. Open an older unit edit in the audit screen → its changes are listed.
2. Change a unit's status → the detail dialog shows the old and new status in Arabic.
3. Edit a person's phone number → one entry, only `MobileNumber`, old and new value, the user's name.
4. Upload then delete an ID document → both appear.
5. Import a package → one "إنشاء" entry per record.

If you build the optional tab:

6. Delete a claim → its history still opens and shows the last values.
7. Log in as a user without access to the full log → the record tab follows the table in section 6.
