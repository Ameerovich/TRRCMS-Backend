# Desktop Integration Guide — Audit trail (سجل التغييرات)

**Date:** December 14, 2026
**Backend branch:** `feature/audit-trail` (on top of `main`)
**Audience:** Desktop application developers

**Release plan:** the branch is pushed but **will not be merged to `main` until the desktop and dashboard screens are ready**. Until then these endpoints exist only on `feature/audit-trail`, not on servers running `main`. Build and test against a backend running that branch, and tell the backend team when your part is ready. The dashboard team has its own guide.

**To run it locally:** `git fetch && git switch feature/audit-trail`, then start the API as usual. The one database migration applies itself on startup, so use a development database.

**Compatibility:** every change is additive. No field was removed, renamed or retyped, and no route changed. Your current build keeps working against this backend.

**Business request:** when a user changes, adds, uploads or deletes anything on a building, apartment, person or claim, show what changed, the old value, the new value, when, and who did it.

---

## 1. What to build

A "سجل التغييرات" panel on four screens: building, property unit, person and claim. Nothing changes in how you save: the backend records every add, edit, upload and delete by itself.

| Screen | Call |
|---|---|
| Building | `GET /api/v1/Buildings/{id}/history` |
| Property unit | `GET /api/v1/PropertyUnits/{id}/history` |
| Person | `GET /api/v1/Persons/{id}/history` |
| Claim | `GET /api/v1/Claims/{id}/history` |

The response is the same for all four, so one shared panel is enough.

---

## 2. Endpoints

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

## 3. How to show an entry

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

## 4. Arabic names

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

## 5. Who sees what

No new permission and no new login is needed.

| Role | Building / unit history | Person / claim history | Full system log (`/api/v1/audit`) |
|---|---|---|---|
| Administrator, Data Manager, Analyst | all | all | yes |
| Field Supervisor | all | all | no |
| Office Clerk (Desk Officer) | all; relations and documents of other clerks' surveys are left out | **own surveys only**, otherwise 403 | no |

On 403, hide the panel or show "لا تملك صلاحية عرض سجل هذا العنصر".

---

## 6. Limits

- Changes that were never logged before this release (notably person edits from the person screen) cannot be recovered.
- Importing writes one "created" entry per record.

## 7. Test checklist

1. Edit a person's phone number → one entry, only `MobileNumber`, old and new value, your name.
2. Save the same form again without changes → no new entry.
3. Change a unit's status → `oldDisplay`/`newDisplay` in Arabic.
4. Upload then delete an ID document → both appear in the person's history.
5. Delete a claim → its history still opens and shows the last values.
6. Import a package → each person shows "إنشاء" with the package number.
7. Log in as a desk officer → own claimant opens; another clerk's claimant gives 403.
