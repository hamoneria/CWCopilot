package app.cwcopilot.mobile

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.viewModels

class MainActivity : ComponentActivity() {
    private val viewModel: MainViewModel by viewModels {
        val container = (application as CWCopilotApplication).container
        MainViewModel.Factory(
            nodeStore = container.nodeStore,
            repository = container.agentRepository,
        )
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            CWCopilotApp(viewModel)
        }
    }
}
