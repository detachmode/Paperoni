import {createRoot} from 'react-dom/client'
import {QueryClientProvider} from '@tanstack/react-query'
import {albumsQuery, client} from './shared/api'
import {loadLanguage} from './i18n'
import {App} from './App'
import './styles/app.css'

void client.prefetchQuery(albumsQuery)
void loadLanguage().then(() => {
    createRoot(document.getElementById('root')!).render(
        <QueryClientProvider client={client}>
            <App/>
        </QueryClientProvider>,
    )
})
