# Expense policy

Policy version: 2026-12-23

This file is an input to the pipeline, alongside `claims.csv` and `documents/`.
Sections 1-3 are passed verbatim to the AI model as its system instruction.
Changing the rules here requires no code change.

## 1. Rules as given

These ten rules are the assignment's policy, reproduced verbatim.

1. Meal: at most 30 EUR. Meal with a client: at most 80 EUR, with the client's name stated.
2. Transport: public transport is always approved. Taxi is approved only when it is for business.
3. Accommodation: at most 120 EUR per night.
4. Equipment, software and services: up to and including 200 EUR is approved. Over 200 EUR goes to manual review.
5. Alcohol is not reimbursed.
6. Personal expenses are not reimbursed.
7. Every claim must have a clear business purpose.
8. The amount in the claim must match the document.
9. The same document submitted more than once goes to manual review.
10. A credit note (negative amount) goes to manual review.

## 2. Categories

Every claim is assigned exactly one of these categories:

`meal`, `transport`, `accommodation`, `equipment`, `software`, `services`, `other`

One category per document. If a document contains line items belonging to several
categories, the category is the one with the largest total amount.

Every claim is assigned exactly one of these decisions:

`APPROVED`, `REJECTED`, `MANUAL_REVIEW`

## 3. House interpretations

The ten rules above leave the following cases open. These are my decisions:

1. **Alcohol on an otherwise valid receipt.** The whole claim is REJECTED, and the
   reasoning names the alcohol line items. We do not reimburse the non-alcohol
   remainder. Rule 5 is unconditional, and partial reimbursement would require
   inventing an approved amount that differs from both the claim and the document.
2. **Amount mismatch tolerance.** The claimed amount must match the document total
   to within 0.01 EUR. A larger difference goes to MANUAL_REVIEW, because the
   discrepancy may be a transcription error rather than an attempt to over-claim.
3. **Non-EUR documents.** If the document is not denominated in EUR, the claim goes
   to MANUAL_REVIEW, unless the document itself clearly states a conversion to EUR.
   We do not apply exchange rates of our own.
4. **Over-limit meals and accommodation.** Rules 1 and 3 state limits as "at most",
   so an amount above the limit is REJECTED, not reduced to the limit and approved.
   Note the contrast with rule 4, which sends over-limit equipment, software and
   services to MANUAL_REVIEW because that rule says so explicitly.
5. **Taxi without a business purpose.** Rule 2 approves a taxi only when it is for
   business. A taxi that is not for business is REJECTED under rules 6 and 7.
6. **Client meal without a named client.** Rule 1 requires the client's name to be
   stated for the 80 EUR limit to apply. If no client is named, the ordinary 30 EUR
   meal limit applies instead.
7. **Category `other`.** No rule in section 1 approves an expense in the `other`
   category, and landing there means the expense did not fit any category the policy
   covers. Such a claim goes to MANUAL_REVIEW, and the reasoning asks the reviewer to
   confirm what was bought.
8. **Documents that mix categories.** The claim's category is the one with the largest
   line-item total, but each limit is applied to the line items of its own category. A
   hotel invoice of 140 EUR made up of a 110 EUR room, a 20 EUR dinner and 10 EUR of
   parking is judged as a 110 EUR room night, a 20 EUR meal and 10 EUR of transport, each
   against its own limit, rather than as 140 EUR of accommodation. If the line items do not
   add up to the claimed total, they are not trusted and the whole amount is tested against
   the dominant category's limit instead.
9. **The amount we report.** The `amount_eur` column of `results.csv` always repeats the
   amount claimed in `claims.csv`. Where the document disagrees, the claim goes to
   MANUAL_REVIEW under interpretation 2 and the reasoning states the document total. The
   pipeline never silently replaces a figure that a person has been asked to check.

### Precedence when rules conflict

Applied in this order; the first matching step decides the outcome.

1. Duplicate document or credit note -> MANUAL_REVIEW.
2. Amount mismatch beyond tolerance, or a non-EUR document without a stated
   conversion -> MANUAL_REVIEW.
3. Rejection rules: alcohol, personal expense, no clear business purpose -> REJECTED.
4. Category limits: meal, client meal, accommodation per night -> REJECTED if over.
   Equipment, software and services over 200 EUR -> MANUAL_REVIEW.
   Category `other` -> MANUAL_REVIEW.
5. Otherwise -> APPROVED.

## 4. Operational fallbacks

Not part of the expense policy. These govern what the pipeline writes when it
cannot reach a policy decision at all.

- The PDF is missing, unreadable, or contains no extractable text -> MANUAL_REVIEW,
  stating which document could not be read.
- The AI model fails after all retries, or returns unusable output -> MANUAL_REVIEW,
  stating that AI processing failed and the claim needs manual handling.

Every claim receives exactly one row in `results.csv`, including failures.
