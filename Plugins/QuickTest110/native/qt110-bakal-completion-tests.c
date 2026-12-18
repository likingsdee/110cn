#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include "qt110-bakal-completion.h"

#define CHECK(expr) do { if (!(expr)) { fprintf(stderr, "FAIL line %d: %s\n", __LINE__, #expr); return EXIT_FAILURE; } } while (0)

int main(void)
{
    Qt110BakalCompletion state = {0};
    Qt110BakalIdentity raid = {17, 8, 0x1000, 0x2000, 73};
    Qt110BakalIdentity reconnect = raid;
    reconnect.connection++;
    Qt110BakalIdentity other_raid = {18, 8, 0x2000, 0x2000, 73};
    CHECK(!qt110_bakal_complete(&state, raid, 1));
    CHECK(!qt110_bakal_arm(&state, raid, 1, 1)); /* alternate N587 kind */
    CHECK(!qt110_bakal_arm(&state, raid, 0, 0)); /* own row missing */
    CHECK(qt110_bakal_arm(&state, raid, 0, 1)); /* decoded own row may have zero cards */
    CHECK(!qt110_bakal_arm(&state, raid, 0, 1)); /* retransmission */
    CHECK(!qt110_bakal_complete(&state, raid, 0)); /* wrong window */
    CHECK(qt110_bakal_complete(&state, raid, 1));
    CHECK(!qt110_bakal_complete(&state, raid, 1)); /* native callback replay */
    CHECK(!qt110_bakal_arm(&state, raid, 0, 1));
    CHECK(qt110_bakal_arm(&state, other_raid, 0, 1));
    CHECK(!qt110_bakal_complete(&state, raid, 1)); /* stale callback */
    CHECK(qt110_bakal_complete(&state, other_raid, 1));

    Qt110BakalCompletion disconnected = {0};
    CHECK(qt110_bakal_arm(&disconnected, raid, 0, 1));
    Qt110BakalIdentity no_connection = raid;
    no_connection.connection = 0;
    CHECK(!qt110_bakal_complete(&disconnected, no_connection, 1));
    CHECK(!qt110_bakal_complete(&disconnected, raid, 1));
    CHECK(qt110_bakal_arm(&disconnected, reconnect, 0, 1));
    CHECK(!qt110_bakal_arm(&disconnected, reconnect, 0, 1));
    CHECK(!qt110_bakal_complete(&disconnected, raid, 1)); /* stale callback from prior transport */
    CHECK(qt110_bakal_complete(&disconnected, reconnect, 1));
    CHECK(!qt110_bakal_complete(&disconnected, reconnect, 1));
    puts("PASS isolated Bakal completion identity, qualification, retransmit and disconnect");
    return EXIT_SUCCESS;
}
