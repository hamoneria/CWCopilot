package app.cwcopilot.mobile

import android.app.Application
import app.cwcopilot.mobile.core.data.AndroidKeystoreCredentialStore
import app.cwcopilot.mobile.core.data.ConnectionNodeStore
import app.cwcopilot.mobile.core.data.AgentSessionRepository
import app.cwcopilot.mobile.core.network.AgentTransportFactory
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

class CWCopilotApplication : Application() {
    val container: ApplicationContainer by lazy {
        ApplicationContainer(this)
    }
}

class ApplicationContainer(application: Application) {
    private val applicationScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val credentialStore = AndroidKeystoreCredentialStore(application)

    val nodeStore = ConnectionNodeStore(application, credentialStore)
    val agentRepository = AgentSessionRepository(
        scope = applicationScope,
        transportProvider = AgentTransportFactory(),
        draftStore = app.cwcopilot.mobile.core.data.AndroidSessionDraftStore(application),
        pcmSink = app.cwcopilot.mobile.core.data.StationPcmPlayback(),
    )
}

