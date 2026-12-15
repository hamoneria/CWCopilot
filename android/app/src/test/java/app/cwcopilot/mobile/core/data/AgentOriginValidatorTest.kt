package app.cwcopilot.mobile.core.data

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class AgentOriginValidatorTest {
    @Test
    fun httpsOriginIsNormalizedWithoutTrailingSlash() {
        assertEquals(
            "https://agent.example.invalid:7310",
            AgentOriginValidator.normalize(
                " HTTPS://Agent.Example.Invalid:7310/ ",
                trustedHttp = false,
            ),
        )
    }

    @Test
    fun httpRequiresExplicitTrustedNetworkChoice() {
        assertThrows(IllegalArgumentException::class.java) {
            AgentOriginValidator.normalize(
                "http://agent.example.invalid:7310",
                trustedHttp = false,
            )
        }

        assertEquals(
            "http://agent.example.invalid:7310",
            AgentOriginValidator.normalize(
                "http://agent.example.invalid:7310",
                trustedHttp = true,
            ),
        )
    }

    @Test
    fun userInfoPathQueryAndFragmentAreRejected() {
        listOf(
            "https://user@agent.example.invalid",
            "https://agent.example.invalid/api/v1",
            "https://agent.example.invalid?token=synthetic",
            "https://agent.example.invalid#fragment",
        ).forEach { value ->
            assertThrows(IllegalArgumentException::class.java) {
                AgentOriginValidator.normalize(value, trustedHttp = false)
            }
        }
    }
}
