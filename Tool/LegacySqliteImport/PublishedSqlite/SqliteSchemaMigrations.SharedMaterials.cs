namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    // The native material lists expose ordinary item cores in fixed slots. Existing
    // character instances and receipts are preserved; conversion is a gameplay operation.
    private const string SharedMaterialAssetsSql = """
        CREATE TABLE local_shared_material_assets (
            account TEXT NOT NULL DEFAULT 'local' REFERENCES local_entry_accounts(account),
            instance_id TEXT NOT NULL UNIQUE CHECK(length(instance_id)=32 AND instance_id NOT GLOB '*[^0-9a-fA-F]*'
                AND instance_id<>'00000000000000000000000000000000'),
            template_json TEXT NOT NULL CHECK(json_valid(template_json)),
            count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295),
            slot INTEGER NOT NULL CHECK(slot BETWEEN 363 AND 374),
            attributes_json TEXT NOT NULL CHECK(json_valid(attributes_json)),
            raw119 BLOB NOT NULL CHECK(typeof(raw119)='blob' AND length(raw119)=119),
            detail BLOB NOT NULL CHECK(typeof(detail)='blob' AND length(detail)<=65536),
            PRIMARY KEY(account,slot),
            CHECK(COALESCE(json_extract(template_json,'$.TemplateId'),0)=CASE slot
                WHEN 363 THEN 3033 WHEN 364 THEN 3034 WHEN 365 THEN 3035
                WHEN 366 THEN 3036 WHEN 367 THEN 3037 WHEN 368 THEN 3262
                WHEN 369 THEN 10100115 WHEN 370 THEN 10100116 WHEN 371 THEN 10099773
                WHEN 372 THEN 10099774 WHEN 373 THEN 10099775 WHEN 374 THEN 10158124 END));
        """;
}
