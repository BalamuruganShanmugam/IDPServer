# Extraction fixtures

Real output of Syncfusion Smart Data Extractor (`DataExtractor.ExtractDataAsJson`, package version 35.1.43), produced from small PDFs written for
this purpose: invoice, claim, application, PO, receipt, plus three layout cases (`dates`, `headerfooter`, `splitone`).

The only change made to the captured JSON is removing the Syncfusion **trial banner** ("Created with a trial version of Syncfusion PDF library ...").
It appears because the capture machine had no Syncfusion license key, it is added to the output as extra text objects and glued onto real lines,
and it does not appear with a license. The extractor does not strip it: hiding a licensing state would be wrong. Everything else is untouched.
