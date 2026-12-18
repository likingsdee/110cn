namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    // This first confirmed catalog supports exactly one purchase per account/product/period.
    // Buyer and reward UID are immutable provenance, independent of later role or item deletion.
    private const string FateExchangeSql = """
        CREATE TABLE local_fate_exchange_purchases (
            account TEXT NOT NULL REFERENCES local_entry_accounts(account),
            event_id INTEGER NOT NULL CHECK(typeof(event_id)='integer' AND event_id=4171),
            product_id INTEGER NOT NULL CHECK(typeof(product_id)='integer'),
            period INTEGER NOT NULL CHECK(typeof(period)='integer' AND
                ((product_id IN (490023504,490023509,490023514,490023515) AND period=0)
                    OR (product_id=490023506 AND period=1) OR (product_id IN (490023507,490023510) AND period=2))),
            period_key TEXT NOT NULL CHECK(typeof(period_key)='text' AND
                ((period=0 AND period_key='') OR (period IN (1,2) AND length(period_key)=8
                    AND period_key NOT GLOB '*[^0-9]*' AND period_key BETWEEN '00010101' AND '99991231'
                    AND COALESCE(strftime('%Y%m%d',substr(period_key,1,4)||'-'||substr(period_key,5,2)||'-'||substr(period_key,7,2),'+0 days')=period_key,0)))),
            purchased INTEGER NOT NULL CHECK(typeof(purchased)='integer' AND purchased=1),
            buyer_character_id INTEGER NOT NULL CHECK(typeof(buyer_character_id)='integer' AND buyer_character_id BETWEEN 1 AND 65535),
            account_revision INTEGER NOT NULL CHECK(typeof(account_revision)='integer' AND account_revision>0),
            character_revision INTEGER NOT NULL CHECK(typeof(character_revision)='integer' AND character_revision>0),
            receipt_key TEXT NOT NULL CHECK(typeof(receipt_key)='text' AND length(receipt_key) BETWEEN 1 AND 256
                AND receipt_key='fate-exchange:4171:'||product_id||':'||period||':'||period_key),
            receipt_input_json TEXT NOT NULL CHECK(typeof(receipt_input_json)='text' AND length(receipt_input_json) BETWEEN 1 AND 65536
                AND json_valid(receipt_input_json) AND json_type(receipt_input_json)='object'
                AND COALESCE(json_type(receipt_input_json,'$.Offer.Product')='object' AND json_type(receipt_input_json,'$.Offer.Material')='object'
                    AND json_extract(receipt_input_json,'$.Offer.Product.TemplateId')=product_id
                    AND json_extract(receipt_input_json,'$.Offer.Product.Kind')=2
                    AND json_extract(receipt_input_json,'$.Offer.Product.FirstBagSlot')=65 AND json_extract(receipt_input_json,'$.Offer.Product.LastBagSlot')=120
                    AND json_extract(receipt_input_json,'$.Offer.Material.TemplateId')=490023498
                    AND json_extract(receipt_input_json,'$.Offer.Material.Kind')=2 AND json_extract(receipt_input_json,'$.Offer.Material.AccountCommonInventory')=1
                    AND json_type(receipt_input_json,'$.Offer.Period')='integer' AND json_extract(receipt_input_json,'$.Offer.Period')=period
                    AND json_type(receipt_input_json,'$.Offer.Cost')='integer' AND json_extract(receipt_input_json,'$.Offer.Cost')=
                        CASE product_id WHEN 490023504 THEN 300 WHEN 490023506 THEN 15 WHEN 490023507 THEN 60
                            WHEN 490023509 THEN 200 WHEN 490023510 THEN 20 WHEN 490023514 THEN 200 WHEN 490023515 THEN 30 END
                    AND json_extract(receipt_input_json,'$.Offer.SourceExpiration')='2030-11-11 06:00:00'
                    AND json_type(receipt_input_json,'$.PeriodKey')='text' AND json_extract(receipt_input_json,'$.PeriodKey')=period_key
                    AND json_type(receipt_input_json,'$.PlannedAt')='integer'
                    AND json_type(receipt_input_json,'$.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.ResourceHash'))=64
                    AND json_extract(receipt_input_json,'$.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
                    AND json_type(receipt_input_json,'$.Offer.Product.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.Offer.Product.ResourceHash'))=64
                    AND json_extract(receipt_input_json,'$.Offer.Product.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
                    AND json_type(receipt_input_json,'$.Offer.Material.ResourceHash')='text' AND length(json_extract(receipt_input_json,'$.Offer.Material.ResourceHash'))=64
                    AND json_extract(receipt_input_json,'$.Offer.Material.ResourceHash') NOT GLOB '*[^0-9a-fA-F]*'
                    AND json_type(receipt_input_json,'$.Request')='object' AND json_type(receipt_input_json,'$.Shop')='object'
                    AND json_type(receipt_input_json,'$.Request.Template')='integer' AND json_extract(receipt_input_json,'$.Request.Template')=product_id
                    AND json_type(receipt_input_json,'$.Request.Count')='integer' AND json_extract(receipt_input_json,'$.Request.Count')=1
                    AND json_extract(receipt_input_json,'$.Request.Npc')=json_extract(receipt_input_json,'$.Shop.Npc')
                    AND json_extract(receipt_input_json,'$.Request.Shop')=json_extract(receipt_input_json,'$.Shop.Shop')
                    AND ((json_extract(receipt_input_json,'$.Shop.Npc')=400001285 AND json_extract(receipt_input_json,'$.Shop.Shop')=400000197
                            AND json_extract(receipt_input_json,'$.Shop.Town')=38 AND json_extract(receipt_input_json,'$.Shop.Area')=1)
                        OR (json_extract(receipt_input_json,'$.Shop.Npc')=400001286 AND json_extract(receipt_input_json,'$.Shop.Shop')=400000199
                            AND json_extract(receipt_input_json,'$.Shop.Town')=135 AND json_extract(receipt_input_json,'$.Shop.Area')=0)),0)),
            receipt_result_json TEXT NOT NULL CHECK(typeof(receipt_result_json)='text' AND length(receipt_result_json) BETWEEN 1 AND 65536
                AND json_valid(receipt_result_json) AND json_type(receipt_result_json)='object'
                AND COALESCE(json_extract(receipt_result_json,'$.Template')=json_extract(receipt_input_json,'$.Offer.Product')
                    AND json_extract(receipt_result_json,'$.Material')=json_extract(receipt_input_json,'$.Offer.Material')
                    AND json_type(receipt_result_json,'$.Count')='integer' AND json_extract(receipt_result_json,'$.Count')=1
                    AND json_type(receipt_result_json,'$.Cost')='integer' AND json_extract(receipt_result_json,'$.Cost')=json_extract(receipt_input_json,'$.Offer.Cost'),0)),
            receipt_grants_json TEXT NOT NULL CHECK(typeof(receipt_grants_json)='text' AND length(receipt_grants_json) BETWEEN 1 AND 65536
                AND json_valid(receipt_grants_json) AND json_type(receipt_grants_json)='array' AND json_array_length(receipt_grants_json)=1
                AND COALESCE(json_type(receipt_grants_json,'$[0]')='object'
                    AND json_type(receipt_grants_json,'$[0].InstanceId')='text'
                    AND length(json_extract(receipt_grants_json,'$[0].InstanceId'))=36
                    AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),9,1)='-' AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),14,1)='-'
                    AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),19,1)='-' AND substr(json_extract(receipt_grants_json,'$[0].InstanceId'),24,1)='-'
                    AND length(replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-',''))=32
                    AND replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-','') NOT GLOB '*[^0-9a-fA-F]*'
                    AND replace(json_extract(receipt_grants_json,'$[0].InstanceId'),'-','')<>'00000000000000000000000000000000'
                    AND json_type(receipt_grants_json,'$[0].TemplateId')='integer' AND json_extract(receipt_grants_json,'$[0].TemplateId')=product_id
                    AND json_type(receipt_grants_json,'$[0].Location')='integer' AND json_extract(receipt_grants_json,'$[0].Location')=0
                    AND json_type(receipt_grants_json,'$[0].Slot')='integer' AND json_extract(receipt_grants_json,'$[0].Slot') BETWEEN 65 AND 120
                    AND json_type(receipt_grants_json,'$[0].Granted')='integer' AND json_extract(receipt_grants_json,'$[0].Granted')=1,0)),
            PRIMARY KEY(account,event_id,product_id,period,period_key),
            UNIQUE(account,account_revision), UNIQUE(account,receipt_key));
        CREATE TRIGGER next_fate_exchange_no_update BEFORE UPDATE ON local_fate_exchange_purchases BEGIN
            SELECT RAISE(ABORT,'Account exchange receipts are immutable');
        END;
        CREATE TRIGGER next_fate_exchange_no_delete BEFORE DELETE ON local_fate_exchange_purchases BEGIN
            SELECT RAISE(ABORT,'Account exchange receipts are permanent');
        END;
        """;
}
