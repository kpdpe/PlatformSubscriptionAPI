using Amazon.Lambda.Core;
using Microsoft.AspNetCore.Identity.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.Organization.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using ScanPay.DataModel.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.GetSubscription
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "GetSubscription::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<GetSubscriptionRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    return await SubscriptionManager.GetSubscriptionAsync(normalizedRequest.AccountID, context);
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "GetSubscription",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
