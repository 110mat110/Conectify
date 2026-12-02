#stage 1
FROM node:26 AS node
# The build uses the npm that comes with the image - no "new major version of npm available" in every build.
ENV NPM_CONFIG_UPDATE_NOTIFIER=false
WORKDIR /app
COPY Conectify.UI/. .
RUN npm install --loglevel=error
RUN npm install chart.js --loglevel=error
# ng build uses the production configuration by default (angular.json); a --prod here went to npm, not to ng.
RUN npm run build
#stage 2
FROM nginx:alpine
COPY --from=node /app/dist/Conectify.UI /usr/share/nginx/html