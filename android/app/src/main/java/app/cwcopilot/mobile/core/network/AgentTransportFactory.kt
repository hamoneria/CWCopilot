package app.cwcopilot.mobile.core.network

import app.cwcopilot.mobile.core.data.ConnectionNode

fun interface AgentTransportProvider {
    fun create(
        node: ConnectionNode,
        accessToken: String?,
        clientInstanceId: String,
    ): AgentTransport
}

class AgentTransportFactory : AgentTransportProvider {
    override fun create(
        node: ConnectionNode,
        accessToken: String?,
        clientInstanceId: String,
    ): AgentTransport {
        val origin = app.cwcopilot.mobile.core.data.AgentOriginValidator.normalize(node.origin, node.trustedHttp)
        require(!node.rustDeskCompatibility || origin.startsWith("http://"))
        fun compatible(client: okhttp3.OkHttpClient) = if (node.rustDeskCompatibility)
            client.newBuilder().socketFactory(RustDeskSocketFactory()).build() else client
        return OkHttpAgentTransport(
            origin = origin,
            accessToken = accessToken,
            clientInstanceId = clientInstanceId,
            commandClient = compatible(OkHttpAgentTransport.defaultCommandClient()),
            eventClient = compatible(OkHttpAgentTransport.defaultEventClient()),
        )
    }
}
