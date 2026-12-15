package app.cwcopilot.mobile.core.data

import java.util.Calendar
import java.util.GregorianCalendar
import java.util.TimeZone
import kotlin.math.ceil

object StationClock {
    fun parseMillis(value: String?): Long? {
        val match = value?.let { Pattern.matchEntire(it) } ?: return null
        return runCatching {
            val g = match.groupValues
            val calendar = GregorianCalendar(TimeZone.getTimeZone("UTC")).apply {
                isLenient = false; clear()
                set(g[1].toInt(), g[2].toInt() - 1, g[3].toInt(), g[4].toInt(), g[5].toInt(), g[6].toInt())
                set(Calendar.MILLISECOND, g[7].padEnd(3, '0').take(3).toInt())
            }
            val offset = if (g[8] == "Z") 0 else (g[9].toInt() * 60 + g[10].toInt()) * if (g[8] == "+") 1 else -1
            calendar.timeInMillis - offset * 60_000L
        }.getOrNull()
    }
    fun remainingSeconds(deadline: String?, serverTime: String?, receivedAtNanos: Long, nowNanos: Long): Long? {
        val end = parseMillis(deadline) ?: return null
        val server = parseMillis(serverTime) ?: return null
        val elapsed = ((nowNanos - receivedAtNanos).coerceAtLeast(0) / 1_000_000L)
        return ceil((end - server - elapsed).coerceAtLeast(0) / 1000.0).toLong()
    }
    private val Pattern = Regex("(\\d{4})-(\\d{2})-(\\d{2})T(\\d{2}):(\\d{2}):(\\d{2})(?:\\.(\\d+))?(Z|[+-])(\\d{2})?:?(\\d{2})?")
}
